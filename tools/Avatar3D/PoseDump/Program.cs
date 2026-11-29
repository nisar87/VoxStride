using System.Globalization;
using System.Text;
using VoxStride.Contracts;
using VoxStride.Core.Avatar;
using VoxStride.Core.Live;

// usage: PoseDump <model.vrm> <out.json> <scenario> [fps] [seconds]
var model = AvatarModel.Load(File.ReadAllBytes(args[0]));
var scenario = args.Length > 2 ? args[2] : "states";
var fps = args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 12;
var poser = new AvatarPoser(model);
var anim = new AvatarAnimator(model);
var motion = new CompanionMotion(7);
var frames = new List<string>();
double t = 0, dt = 1.0 / fps;
var labels = new List<string>();

void Run(double seconds, string label, Func<double, (double voice, double mic)>? audio = null, int every = 0)
{
    var start = t; var n = (int)(seconds * fps);
    for (var i = 0; i < n; i++)
    {
        var (voice, mic) = audio?.Invoke(t - start) ?? (0, 0);
        var p = motion.Update(t, voice, mic, 0.4);
        var blink = (t % 4.1) < 0.12 ? 1f : 0f;
        poser.Update(anim.Pose(p, t, blink), (float)dt);
        if (every == 0 || i % every == 0 || i == n - 1) { frames.Add(Frame(p)); labels.Add(label); }
        t += dt;
    }
}

string Frame(CompanionPose p)
{
    var sb = new StringBuilder("{\"w\":[");
    for (var i = 0; i < poser.World.Length; i++)
    {
        var m = poser.World[i];
        if (i > 0) sb.Append(',');
        sb.Append(string.Create(CultureInfo.InvariantCulture, $"[{m.M11},{m.M12},{m.M13},{m.M14},{m.M21},{m.M22},{m.M23},{m.M24},{m.M31},{m.M32},{m.M33},{m.M34},{m.M41},{m.M42},{m.M43},{m.M44}]"));
    }
    sb.Append("],\"m\":[");
    for (var i = 0; i < poser.MorphWeights.Length; i++)
    {
        if (i > 0) sb.Append(',');
        sb.Append('[').Append(string.Join(',', poser.MorphWeights[i].Select(x => x.ToString("0.###", CultureInfo.InvariantCulture)))).Append(']');
    }
    sb.Append(string.Create(CultureInfo.InvariantCulture, $"],\"g\":\"{p.Gesture}\",\"mouth\":\"{p.Mouth}\"}}"));
    return sb.ToString();
}

(double, double) Talk(double x) => (Math.Max(0, 0.15 + 0.35 * Math.Sin(x * 9.1) * Math.Sin(x * 3.7) + 0.2 * Math.Sin(x * 17)), 0);

motion.OnState(CompanionState.Connecting, t);
switch (scenario)
{
    case "states":
        Run(1.5, "idle", every: 18);
        motion.OnState(CompanionState.Listening, t); Run(2.2, "greeting", every: 26);
        motion.OnState(CompanionState.Hearing, t); Run(1.5, "listening", _ => (0, 0.4), every: 18);
        motion.OnState(CompanionState.Thinking, t); Run(1.5, "thinking", every: 18);
        motion.OnState(CompanionState.Working, t); motion.OnToolStarted(t); Run(1.5, "working", every: 18);
        motion.OnState(CompanionState.Speaking, t); motion.OnAssistantText("So here's the plan, it's simple.", true, t); Run(1.5, "speaking", Talk, every: 6);
        motion.OnState(CompanionState.Listening, t); motion.OnToolFinished(true, true, t); Run(2.0, "celebrate", every: 8);
        motion.OnState(CompanionState.AwaitingYes, t); Run(1.2, "asking", every: 14);
        motion.SleepNow(t); Run(1.0, "asleep", every: 12);
        break;
    case "wave":
        motion.OnState(CompanionState.Listening, t); Run(2.4, "wave");
        break;
    case "talk":
        motion.OnState(CompanionState.Speaking, t); motion.OnAssistantText("Here's the weather for Lahore today.", true, t); Run(3, "talk", Talk);
        break;
}
File.WriteAllText(args[1], "{\"frames\":[" + string.Join(",", frames) + "],\"labels\":[" + string.Join(",", labels.Select(l => $"\"{l}\"")) + "]}");
Console.WriteLine($"{frames.Count} frames, {model.TriangleCount:N0} triangles, {model.Nodes.Length} nodes, warnings: {string.Join("; ", model.Warnings)}");
