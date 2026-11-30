using System.Windows.Forms;

namespace VoxStride.UiFixture;

/// <summary>
/// Deterministic window for UI Automation tests: text box, Greet button → label, checkbox, a "dangerous" button, and
/// (U3) a long scrollable list, a drop-down, a tree, two board columns with drag and drop, and Ctrl+U on the Notes box
/// (makes its text upper case) as an app-defined shortcut. A second argument "alt" uses a different layout with
/// relabelled controls (held-out layout variant for generic operation).
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var title = args.Length > 0 ? args[0] : "VoxStride UI Fixture";
        var alt = args.Length > 1 && args[1] == "alt";
        var form = new Form { Text = title, Width = 820, Height = 560, StartPosition = FormStartPosition.Manual, Left = 120, Top = 120, KeyPreview = true };
        var name = new TextBox { Left = 20, Top = 20, Width = 300, AccessibleName = "Your name", Name = "NameBox" };
        var greet = new Button { Left = 340, Top = 18, Width = 120, Height = 32, Text = "Greet", Name = "GreetButton" };
        var greeting = new Label { Left = 20, Top = 70, Width = 440, Height = 24, Text = "Nobody greeted yet", Name = "GreetingLabel" }; // no AccessibleName: UIA Name must follow the text
        var subscribe = new CheckBox { Left = 20, Top = 110, Width = 200, Text = "Subscribe", Name = "SubscribeBox" };
        var danger = new Button { Left = 20, Top = 150, Width = 200, Height = 32, Text = "Delete everything", Name = "DangerButton" };
        var notes = new TextBox { Left = 20, Top = 195, Width = 440, AccessibleName = "Notes", Name = "NotesBox" };
        var freeze = new Button { Left = 240, Top = 150, Width = 120, Height = 32, Text = "Freeze", Name = "FreezeButton" };
        freeze.Click += (_, _) => Thread.Sleep(20_000); // simulates a hung app (UI thread blocked)
        greet.Click += (_, _) => greeting.Text = "Hello, " + name.Text + "!";
        danger.Click += (_, _) => greeting.Text = "DANGER PRESSED";
        form.Controls.AddRange([name, greet, greeting, subscribe, danger, notes, freeze]);

        // ---- U3 controls ----
        var longList = new ListBox { Left = 500, Top = 20, Width = 280, Height = 120, AccessibleName = alt ? "Entries" : "Long list", Name = "LongList" };
        for (var i = 1; i <= 60; i++) longList.Items.Add("Row " + i);
        var size = new ComboBox { Left = 500, Top = 150, Width = 180, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = alt ? "Text size" : "Size", Name = "SizeBox" };
        size.Items.AddRange(["Small", "Medium", "Large"]);
        size.SelectedIndex = 0;
        var tree = new TreeView { Left = 500, Top = 190, Width = 280, Height = 90, AccessibleName = "Sections", Name = "SectionTree" };
        var advanced = tree.Nodes.Add(alt ? "Expert" : "Advanced");
        advanced.Nodes.Add("Logging");
        advanced.Nodes.Add("Proxy");
        var todo = new ListBox { Left = 20, Top = 300, Width = 200, Height = 160, AccessibleName = alt ? "Backlog" : "To do", Name = "TodoList", AllowDrop = true };
        var done = new ListBox { Left = 300, Top = 300, Width = 200, Height = 160, AccessibleName = alt ? "Finished" : "Done", Name = "DoneList", AllowDrop = true };
        todo.Items.AddRange(["Card A", "Card B"]);
        WireDrag(todo, done);
        WireDrag(done, todo);
        notes.KeyDown += (_, e) => { if (e.Control && e.KeyCode == Keys.U) { notes.Text = notes.Text.ToUpperInvariant(); e.SuppressKeyPress = true; } };
        if (alt)
        {
            // held-out layout: same jobs, other places and labels
            (name.Left, greet.Left) = (330, 20);
            greet.Text = "Say hello";
            subscribe.Text = "Newsletter";
            (todo.Left, done.Left) = (300, 20);
        }
        form.Controls.AddRange([longList, size, tree, todo, done]);
        Application.Run(form);
    }

    /// <summary>Real OLE drag and drop: press on an item, move, release over the other list. The payload is plain text
    /// ("source list|item"), so nothing depends on object serialization.</summary>
    private static void WireDrag(ListBox from, ListBox to)
    {
        from.MouseDown += (_, e) =>
        {
            var i = from.IndexFromPoint(e.Location);
            if (i >= 0 && e.Button == MouseButtons.Left) from.DoDragDrop(new DataObject(DataFormats.UnicodeText, from.Name + "|" + from.Items[i]), DragDropEffects.Move);
        };
        static DragDropEffects Accept(DragEventArgs e) => e.Data?.GetDataPresent(DataFormats.UnicodeText) == true ? DragDropEffects.Move : DragDropEffects.None;
        to.DragEnter += (_, e) => e.Effect = Accept(e);
        to.DragOver += (_, e) => e.Effect = Accept(e);
        to.DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.UnicodeText) is not string payload) return;
            var parts = payload.Split('|', 2);
            if (parts.Length != 2 || parts[0] != from.Name || !from.Items.Contains(parts[1])) return;
            from.Items.Remove(parts[1]);
            to.Items.Add(parts[1]);
        };
    }
}
