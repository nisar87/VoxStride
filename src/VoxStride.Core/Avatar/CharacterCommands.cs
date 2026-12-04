using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace VoxStride.Core.Avatar;

/// <summary>Movement commands for the on-screen character, recognised locally (no AI).</summary>
public enum CharacterCommand { None, ComeHere, SitDown, StandUp, Dance, StayThere, MoveFreely, Wave, Walk, MuteMic }

/// <summary>
/// Recognises short movement commands in English, Roman Urdu and Urdu script ("come here", "sit down", "stand up", "dance",
/// "stay there", "baith jao", "idhar aao", "ادھر آؤ"…) from what the user said or typed. Deliberately strict: the whole
/// utterance must be the command, apart from polite filler and the character's name, so "sit down and write a letter" or
/// "stop" (said to interrupt the reply) never move the character and still reach the assistant.
/// </summary>
public static class CharacterCommands
{
    private static readonly (CharacterCommand Command, string[] Phrases)[] Table =
    [
        (CharacterCommand.ComeHere, [
            "come here", "come over here", "come back", "come closer", "come to me", "get over here", "come home",
            "idhar aao", "idhar ao", "idhr aao", "idhar aa jao", "idhar aajao", "idher aao", "yahan aao", "yahan ao", "yahaan aao",
            "wapas aao", "wapis aao", "mere paas aao", "paas aao",
            "ادھر آؤ", "ادھر آو", "ادھر آ جاؤ", "یہاں آؤ", "واپس آؤ", "میرے پاس آؤ", "پاس آؤ"]),
        (CharacterCommand.SitDown, [
            "sit down", "sit", "have a seat", "take a seat", "go sit down",
            "baith jao", "baith jaao", "beth jao", "baith jaiye", "baith jayen", "baitho", "betho", "bethjao", "baithjao",
            "بیٹھ جاؤ", "بیٹھ جاو", "بیٹھو", "بیٹھ جائیں"]),
        (CharacterCommand.StandUp, [
            "stand up", "get up", "stand",
            "khade ho jao", "khare ho jao", "khara ho jao", "khari ho jao", "kharay ho jao", "uth jao", "utho", "uthiye", "uth jaiye",
            "کھڑے ہو جاؤ", "کھڑی ہو جاؤ", "کھڑا ہو جا", "اٹھو", "اٹھ جاؤ", "اٹھیے"]),
        (CharacterCommand.Dance, [
            "dance", "dance for me", "do a dance", "show me a dance", "dance karo", "dance kro", "naacho", "nacho", "naach ke dikhao",
            "show me your moves", "show me some moves", "show me your dance moves", "bust a move", "dance karke dikhao", "dance kar ke dikhao",
            "naach kar dikhao", "dance shuru karo", "naachna shuru karo",
            "ناچو", "ڈانس کرو", "ناچ کے دکھاؤ"]),
        (CharacterCommand.StayThere, [
            "stay there", "stay", "stay here", "stay put", "stop moving", "stop walking", "dont move", "do not move", "dont walk around",
            "wahin raho", "wahan raho", "wahein raho", "yahin raho", "yaheen raho", "wahin ruko", "yahin ruko",
            "وہیں رہو", "وہاں رہو", "یہیں رہو", "وہیں رکو", "یہیں رکو"]),
        (CharacterCommand.MoveFreely, [
            "move", "move around", "walk around", "you can move", "you can walk around", "feel free to move", "start moving",
            "ghoomo", "ghumo", "ghoom lo", "ghoomo phiro", "chalo phiro",
            "گھومو", "گھومو پھرو", "چلو پھرو"]),
        // P1 (owner report 2026-12-04): "walk" had no command at all, so it never moved the character
        (CharacterCommand.Walk, [
            "walk", "take a walk", "go for a walk", "walk somewhere", "walk around the screen", "go walk", "walk karo", "chal ke dikhao",
            "chal kar dikhao", "chalna shuru karo", "thora chalo", "thoda chalo", "چل کے دکھاؤ", "چلنا شروع کرو"]),
        // P1 (owner report 2026-12-04, "mute yourself" could not be done): muting is done at once, locally
        (CharacterCommand.MuteMic, [
            "mute yourself", "mute", "mute the mic", "mute your mic", "mute the microphone", "mute your microphone", "mute mic",
            "turn off the mic", "turn off your mic", "turn off the microphone", "stop listening", "go on mute",
            "mic band karo", "mic band kar do", "mic off karo", "mic off kar do", "mute ho jao", "mute karo", "khud ko mute karo",
            "مائیک بند کرو", "میوٹ ہو جاؤ"]),
        (CharacterCommand.Wave, [
            "wave", "wave at me", "wave to me", "wave karo", "hath hilao", "haath hilao",
            "ہاتھ ہلاؤ"]),
    ];

    // polite filler that may surround a command ("can you please sit down now", "zara idhar aao na", "nova, dance")
    private static readonly HashSet<string> Filler = new(StringComparer.Ordinal)
    {
        "please", "plz", "pls", "now", "can", "could", "would", "will", "you", "hey", "hi", "ok", "okay", "just", "kindly", "quickly",
        "right", "again", "a", "bit", "little", "for", "me", "thanks", "thank",
        "ji", "zara", "jaldi", "yaar", "na", "bhi", "abhi", "jani", "jaan",
        "جی", "ذرا", "جلدی", "یار", "نا", "بھی", "ابھی", "پلیز", "براہ", "کرم",
    };

    private static readonly Dictionary<string, CharacterCommand> Phrases = Build();

    private static Dictionary<string, CharacterCommand> Build()
    {
        var d = new Dictionary<string, CharacterCommand>(StringComparer.Ordinal);
        foreach (var (c, ps) in Table)
            foreach (var p in ps)
            {
                var key = Key(p, null);
                if (key.Length > 0) d.TryAdd(key, c);
            }
        return d;
    }

    // "dancing", "walking"… are the same request as the verb ("start dancing", "keep walking")
    private static readonly Dictionary<string, string> Forms = new(StringComparer.Ordinal)
    {
        ["dancing"] = "dance", ["walking"] = "walk", ["waving"] = "wave", ["moving"] = "move", ["sitting"] = "sit", ["standing"] = "stand",
    };
    // words that only introduce the request ("start dancing", "let's dance", "go and sit down", "do some dancing")
    private static readonly HashSet<string> Lead = new(StringComparer.Ordinal) { "start", "begin", "keep", "lets", "let", "us", "go", "and", "do", "some", "try" };

    /// <summary>The command this utterance is, or <see cref="CharacterCommand.None"/>.</summary>
    public static CharacterCommand Parse(string? text, string? characterName = null)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 80) return CharacterCommand.None;   // commands are short
        var key = Key(text, characterName);
        if (key.Length == 0) return CharacterCommand.None;
        if (Phrases.TryGetValue(key, out var c)) return c;
        var words = key.Split(' ').Select(w => Forms.TryGetValue(w, out var f) ? f : w).ToList();
        while (words.Count > 1 && Lead.Contains(words[0])) words.RemoveAt(0);   // "don't dance" keeps "dont": never a command
        return Phrases.TryGetValue(string.Join(' ', words), out c) ? c : CharacterCommand.None;
    }

    /// <summary>Lower case, punctuation (Latin and Urdu) removed, apostrophes dropped ("don't" → "dont"), filler and the
    /// character's name removed, single spaces.</summary>
    private static string Key(string text, string? name)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.Normalize(NormalizationForm.FormC).ToLowerInvariant())
        {
            if (ch is '\'' or '’' or '‘') continue;
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            sb.Append(char.IsLetterOrDigit(ch) || cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark ? ch : ' ');
        }
        var names = (name ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var words = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !Filler.Contains(w) && !names.Contains(w));
        return string.Join(' ', words);
    }

    /// <summary>A short, friendly line for the status/notice (the live voice answers by itself).</summary>
    public static string Acknowledge(CharacterCommand c) => c switch
    {
        CharacterCommand.ComeHere => "Coming!",
        CharacterCommand.SitDown => "Sitting down",
        CharacterCommand.StandUp => "Standing up",
        CharacterCommand.Dance => "Dancing!",
        CharacterCommand.StayThere => "Staying here (movement paused)",
        CharacterCommand.MoveFreely => "Free to move around again",
        CharacterCommand.Wave => "👋",
        CharacterCommand.Walk => "Going for a little walk",
        CharacterCommand.MuteMic => "Microphone muted. Click the mic button or press the mute shortcut to talk again.",
        _ => "",
    };
}
