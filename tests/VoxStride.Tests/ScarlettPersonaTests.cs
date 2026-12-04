using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using VoxStride.Contracts;
using VoxStride.Core.Agent;
using VoxStride.Core.Avatar;
using VoxStride.Core.Live;
using VoxStride.Providers;
using Xunit;

namespace VoxStride.Tests;

/// <summary>Scarlett Velvet (owner 2026-12-04): the eighth Signature character, her persistent persona with Conversation
/// Style levels, provider-specific voice direction, flirtatious body language with cooldowns, Professional suppression,
/// the pink-face vs muted-red distinction, and that nothing of her persona reaches other characters.</summary>
public sealed class ScarlettPersonaTests
{
    private static string Repo()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "VoxStride.sln"))) dir = Path.GetDirectoryName(dir)!;
        return dir;
    }

    private static string Assets => Path.Combine(Repo(), "src", "VoxStride.Desktop", "Assets", "Interactive3D");
    private static JsonObject Manifest(string id) => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(Assets, id, "character.json")))!;
    private static PersonaSpec Scarlett() => ConversationPersona.FromManifest(Manifest("scarlett-velvet")["persona"] as JsonObject)!;
    private static AvatarModel ScarlettModel() => AvatarModel.Load(File.ReadAllBytes(Path.Combine(Repo(), "art", "characters3d", "scarlett-velvet", "source", "Scarlett_Velvet.vrm")));

    [Fact]
    public void The_gallery_has_exactly_the_eight_official_Signature_characters()
    {
        var ids = Directory.EnumerateDirectories(Assets).Select(Path.GetFileName).OrderBy(x => x).ToArray();
        Assert.Equal("ayaan-vector,kai-scout,nova-celestia,rehan-regent,sage-oracle,scarlett-velvet,vela-prism,zara-kitty", string.Join(",", ids));
        foreach (var id in ids) Assert.True(Manifest(id!)["official"]?.GetValue<bool>() == true, id);
        var s = Manifest("scarlett-velvet");
        Assert.Equal("female", s["gender"]!.GetValue<string>());
        Assert.Equal(8, s["order"]!.GetValue<int>());
        Assert.Equal("flirtatious", s["behaviour"]!.GetValue<string>());
    }

    [Fact]
    public void The_supplied_model_is_used_unchanged_with_its_expressions()
    {
        var bytes = File.ReadAllBytes(Path.Combine(Repo(), "art", "characters3d", "scarlett-velvet", "source", "Scarlett_Velvet.vrm"));
        Assert.Equal("fa80327b754cce12690a74211e7916f2cc798a476573ef353563552972e30936", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant());
        var m = AvatarModel.Load(bytes);
        Assert.Equal("VRM 1.0", m.Format);
        foreach (var e in new[] { "aa", "ih", "ou", "ee", "oh", "blink", "blinkLeft", "blinkRight", "happy", "relaxed", "sad", "surprised", "angry" })
            Assert.True(m.Expressions.ContainsKey(e), e);
        Assert.False(m.Meta.AllowRedistribution);
    }

    [Fact]
    public void Persona_parses_with_Bold_default_and_provider_voices()
    {
        var p = Scarlett();
        Assert.Equal(ConversationStyle.Bold, p.DefaultStyle);
        Assert.StartsWith("You are Scarlett Velvet", p.Prompt);
        Assert.Equal("Despina", p.Voices["gemini"]);
        Assert.Equal("coral", p.Voices["openai"]);
        Assert.Contains("darling", p.Terms);
        Assert.Contains(p.Voices["gemini"], GeminiVoice.Voices);
        Assert.Contains(p.Voices["openai"], OpenAIVoice.Voices);
        Assert.Equal(VoiceGender.Female, VoiceGenders.Of(p.Voices["gemini"]));
        Assert.Equal(VoiceGender.Female, VoiceGenders.Of(p.Voices["openai"]));
        // the other seven have no persona: they keep their own simple personality, unchanged
        foreach (var id in new[] { "nova-celestia", "zara-kitty", "ayaan-vector", "kai-scout", "sage-oracle", "rehan-regent", "vela-prism" })
            Assert.Null(ConversationPersona.FromManifest(Manifest(id)["persona"] as JsonObject));
    }

    [Theory]
    [InlineData(ConversationStyle.Charming, "CHARMING")]
    [InlineData(ConversationStyle.Flirty, "FLIRTY")]
    [InlineData(ConversationStyle.Bold, "BOLD")]
    public void Each_flirt_level_keeps_the_personality_boundaries_and_plain_task_content(ConversationStyle style, string marker)
    {
        var text = ConversationPersona.Compose("Scarlett Velvet", Scarlett(), style, nicknames: true);
        Assert.Contains("You are Scarlett Velvet", text);
        Assert.Contains(marker, text);
        Assert.Contains("never vulgar", text);
        Assert.Contains("tool argument", text);                                  // personality never reaches tool arguments or documents
        Assert.Contains("darling", text);
    }

    [Fact]
    public void Professional_drops_all_flirting_and_affectionate_names()
    {
        var text = ConversationPersona.Compose("Scarlett Velvet", Scarlett(), ConversationStyle.Professional, nicknames: true);
        Assert.Contains("PROFESSIONAL", text);
        Assert.DoesNotContain("flirtatious,", text);
        Assert.DoesNotContain("handsome", text);
        Assert.DoesNotContain("sweetheart", text);
        Assert.Equal(0, ConversationPersona.FlirtLevel(ConversationStyle.Professional));
        Assert.True(ConversationPersona.FlirtLevel(ConversationStyle.Bold) > ConversationPersona.FlirtLevel(ConversationStyle.Flirty));
        Assert.True(ConversationPersona.FlirtLevel(ConversationStyle.Flirty) > ConversationPersona.FlirtLevel(ConversationStyle.Charming));
    }

    [Fact]
    public void Affectionate_names_can_be_turned_off_independently()
    {
        var text = ConversationPersona.Compose("Scarlett Velvet", Scarlett(), ConversationStyle.Bold, nicknames: false);
        Assert.Contains("BOLD", text);
        Assert.Contains("turned off affectionate names", text);
        Assert.DoesNotContain("Affectionate terms you may use", text);
    }

    [Fact]
    public void Style_parsing_falls_back_to_the_default()
    {
        Assert.Equal(ConversationStyle.Flirty, ConversationPersona.Parse("flirty", ConversationStyle.Bold));
        Assert.Equal(ConversationStyle.Bold, ConversationPersona.Parse("nonsense", ConversationStyle.Bold));
        Assert.Equal(ConversationStyle.Bold, ConversationPersona.Parse(null, ConversationStyle.Bold));
        Assert.Equal(ConversationStyle.Bold, ConversationPersona.Parse("99", ConversationStyle.Bold));
    }

    [Fact]
    public void Voice_direction_is_per_provider_and_professional_is_neutral()
    {
        var p = Scarlett();
        Assert.Contains("alluring", ConversationPersona.Delivery(p, "openai", ConversationStyle.Bold));
        Assert.Contains("alluring", ConversationPersona.Delivery(p, "gemini", ConversationStyle.Flirty));
        Assert.Contains("laugh", ConversationPersona.Delivery(p, "live", ConversationStyle.Bold));
        Assert.DoesNotContain("alluring", ConversationPersona.Delivery(p, "openai", ConversationStyle.Professional));
        Assert.Null(ConversationPersona.Delivery(p, "windows", ConversationStyle.Bold));       // no prosody controls there: nothing faked
        Assert.Null(ConversationPersona.Delivery(null, "openai", ConversationStyle.Bold));
        foreach (var d in p.Delivery.Values) { Assert.Contains("whisper", d); }               // explicitly no exaggerated whispering
    }

    [Fact]
    public async Task OpenAI_and_Gemini_voices_send_the_character_delivery_in_the_same_request()
    {
        var p = Scarlett();
        var h1 = new FixtureHandler(FixtureHandler.Status(HttpStatusCode.OK, "RIFF"));
        await new OpenAIVoice("k", "coral", handler: h1, delivery: ConversationPersona.Delivery(p, "openai", ConversationStyle.Bold)).SynthesizeAsync("All done, sweetheart.", CancellationToken.None);
        var body = JsonNode.Parse(h1.Requests.Single().Body)!;
        Assert.Contains("alluring", body["instructions"]!.GetValue<string>());
        Assert.Equal("All done, sweetheart.", body["input"]!.GetValue<string>());          // the words are untouched

        var h2 = new FixtureHandler(FixtureHandler.Status(HttpStatusCode.OK, """{"candidates":[{"content":{"parts":[{"inlineData":{"mimeType":"audio/L16;rate=24000","data":"AAAAAA=="}}]}}]}"""));
        await new GeminiVoice("k", "Despina", handler: h2, models: ["m"], delivery: ConversationPersona.Delivery(p, "gemini", ConversationStyle.Bold)).SynthesizeAsync("Hello, handsome.", CancellationToken.None);
        var g = JsonNode.Parse(h2.Requests.Single().Body)!;
        var text = g["contents"]![0]!["parts"]![0]!["text"]!.GetValue<string>();
        Assert.Contains("alluring", text);
        Assert.EndsWith(":\nHello, handsome.", text);
        Assert.Equal("Despina", g["generationConfig"]!["speechConfig"]!["voiceConfig"]!["prebuiltVoiceConfig"]!["voiceName"]!.GetValue<string>());

        // every other character keeps the old neutral direction
        var h3 = new FixtureHandler(FixtureHandler.Status(HttpStatusCode.OK, "RIFF"));
        await new OpenAIVoice("k", "marin", handler: h3).SynthesizeAsync("Hi", CancellationToken.None);
        Assert.Equal(OpenAIVoice.DefaultInstructions, JsonNode.Parse(h3.Requests.Single().Body)!["instructions"]!.GetValue<string>());
    }

    [Fact]
    public void Live_instructions_carry_the_persona_and_switching_removes_it()
    {
        var p = Scarlett();
        var scarlett = LiveCompanion.BuildInstruction(new LiveOptions
        {
            AssistantName = "Scarlett", Personality = ConversationPersona.Compose("Scarlett Velvet", p, ConversationStyle.Bold, true),
            VoiceDelivery = ConversationPersona.Delivery(p, "live", ConversationStyle.Bold),
        });
        Assert.Contains("You are Scarlett Velvet", scarlett);
        Assert.Contains("alluring", scarlett);
        Assert.Contains("Only report what tools actually confirmed", scarlett);              // task rules are untouched
        var nova = LiveCompanion.BuildInstruction(new LiveOptions { AssistantName = "Nova", Personality = "Graceful and expressive." });
        Assert.DoesNotContain("Scarlett", nova);
        Assert.DoesNotContain("darling", nova);
        Assert.DoesNotContain("alluring", nova);
    }

    [Fact]
    public void Classic_runs_append_the_persona_only_when_there_is_one()
    {
        Assert.Equal("", RunCoordinator.PersonaNote(null));
        Assert.Equal("", RunCoordinator.PersonaNote(() => null));
        Assert.Equal("", RunCoordinator.PersonaNote(() => throw new InvalidOperationException("x")));
        var note = RunCoordinator.PersonaNote(() => "You are Scarlett Velvet.");
        Assert.Contains("spoken replies only", note);
        Assert.Contains("You are Scarlett Velvet.", note);
    }

    // ---------------- body language ----------------

    private static CompanionMotion Motion(double flirt, bool reserved = false) =>
        new(seed: 3) { Style = MotionStyle.Default with { Flirt = flirt, Reserved = reserved } };

    [Fact]
    public void Other_characters_never_wink_or_blow_kisses()
    {
        for (var seed = 0; seed < 40; seed++)
        {
            var m = new CompanionMotion(seed);
            m.OnState(CompanionState.Listening, 0); m.Update(0.1, 0, 0);
            m.OnUserText("you look beautiful today", 5);
            m.OnAssistantText("Thank you, darling! All done.", true, 6);
            m.OnToolFinished(true, true, 9); m.OnToolFinished(true, true, 20); m.OnToolFinished(true, true, 40);
            m.OnAssistantText("Goodbye, take care!", true, 60);
            for (var t = 5.0; t < 70; t += 0.25) Assert.DoesNotContain(m.Update(t, 0, 0).Gesture, new[] { Gesture.Wink, Gesture.BlowKiss, Gesture.HandToHeart });
        }
    }

    [Fact]
    public void A_compliment_gets_a_charming_reaction_with_a_blush()
    {
        var seen = new System.Collections.Generic.HashSet<Gesture>();
        for (var seed = 0; seed < 30; seed++)
        {
            var m = new CompanionMotion(seed) { Style = MotionStyle.Default with { Flirt = 1 } };
            m.OnState(CompanionState.Listening, 0); m.Update(0.1, 0, 0);
            m.OnUserText("you look gorgeous", 5);
            var p = m.Update(5.4, 0, 0);
            seen.Add(p.Gesture);
            Assert.True(p.Blush > 0.5, $"blush {p.Blush}");
            Assert.True(p.Smile >= 1.0);
        }
        Assert.Contains(Gesture.HandToHeart, seen);
        Assert.Contains(Gesture.Wink, seen);
        Assert.Contains(Gesture.HeadTilt, seen);
    }

    [Fact]
    public void A_wink_closes_one_eye_and_is_not_repeated_within_its_cooldown()
    {
        var m = Motion(1);
        m.OnState(CompanionState.Listening, 0); m.Update(0.1, 0, 0);
        Assert.True(m.PerformIdle(Gesture.Wink, 1));
        var peak = Enumerable.Range(0, 40).Select(i => m.Update(1 + i * 0.025, 0, 0)).OrderByDescending(p => Math.Max(p.WinkL, p.WinkR)).First();
        Assert.True(Math.Max(peak.WinkL, peak.WinkR) > 0.8);
        Assert.True(Math.Min(peak.WinkL, peak.WinkR) < 0.01);                                   // one eye only
        m.Update(3, 0, 0);
        Assert.False(m.PerformIdle(Gesture.Wink, 10));                                         // 25 s cooldown: no wink loops
        Assert.True(GesturePolicy.Cooldown(Gesture.BlowKiss) >= 60);
    }

    [Fact]
    public void Professional_suppresses_romantic_gestures_and_hearts()
    {
        var m = Motion(0, reserved: true);
        m.OnState(CompanionState.Listening, 0); m.Update(0.1, 0, 0);
        Assert.False(m.PerformIdle(Gesture.Wink, 1));
        Assert.False(m.PerformIdle(Gesture.BlowKiss, 2));
        Assert.False(m.PerformIdle(Gesture.HandToHeart, 3));
        m.OnUserText("I love you, you're beautiful", 5);
        m.OnPoke(8);
        for (var t = 5.0; t < 12; t += 0.1)
        {
            var p = m.Update(t, 0, 0);
            Assert.NotEqual("hearts", p.Fx);
            Assert.DoesNotContain(p.Gesture, new[] { Gesture.Wink, Gesture.BlowKiss, Gesture.HandToHeart, Gesture.HeartHands });
            Assert.NotEqual(Mood.Love, p.Mood);
        }
    }

    [Fact]
    public void Affectionate_words_and_compliments_are_recognised()
    {
        Assert.True(CompanionMotion.Compliment("Tum bohat khoobsurat ho"));
        Assert.True(CompanionMotion.Compliment("You're so smart"));
        Assert.False(CompanionMotion.Compliment("open notepad please"));
        Assert.True(CompanionMotion.Affectionate("Anything for you, darling."));
        Assert.False(CompanionMotion.Affectionate("The file is saved."));
        Assert.True(CompanionMotion.Goodbye("Take care, handsome. Go have a wonderful day."));
    }

    [Fact]
    public void The_3D_wink_uses_the_models_own_one_eye_shapes()
    {
        var anim = new AvatarAnimator(ScarlettModel());
        var r = anim.Pose(new CompanionPose { Lid = 1, WinkL = 1 }, 0, 0);
        Assert.True(r.Expressions.GetValueOrDefault("blinkLeft") > 0.9f);
        Assert.False(r.Expressions.ContainsKey("blinkRight"));
        r = anim.Pose(new CompanionPose { Lid = 1, WinkR = 1 }, 0, 0);
        Assert.True(r.Expressions.GetValueOrDefault("blinkRight") > 0.9f);
    }

    [Fact]
    public void Muted_turns_only_the_eyes_red_and_blush_clears_fully()
    {
        // owner 2026-12-04: "no mute icon on the face of the character, just red eyes are enough"
        var poser = new AvatarPoser(ScarlettModel());
        Assert.True(poser.HasLuminousParts);
        Assert.True(poser.HasEyeLights);
        poser.Update(new AvatarRigPose(), 1 / 30f);
        var before = poser.MaterialStates.ToArray();
        poser.BlushAmount = 1; poser.Update(new AvatarRigPose(), 1 / 30f);
        Assert.Contains(Enumerable.Range(0, before.Length), i => poser.MaterialStates[i].Emissive != before[i].Emissive);
        // muted wins over a blush on the eyes; every other part keeps exactly its own colour
        poser.BlushAmount = 0; poser.EmissiveTintAmount = 1; poser.Update(new AvatarRigPose(), 1 / 30f);
        var eyes = poser.Model.EyeMaterials;
        Assert.NotEmpty(eyes);
        for (var i = 0; i < before.Length; i++)
        {
            var e = poser.MaterialStates[i].Emissive;
            if (eyes.Contains(i)) Assert.True(e.X > e.Y * 3 && e.X > e.Z * 3, $"eye material {i}: {e}");
            else Assert.Equal(before[i].Emissive, e);
        }
        poser.EmissiveTintAmount = 0; poser.Update(new AvatarRigPose(), 1 / 30f);
        for (var i = 0; i < before.Length; i++) Assert.Equal(before[i].Emissive, poser.MaterialStates[i].Emissive);   // original colours restored
    }

    [Theory]
    [InlineData("ayaan-vector", "Ayaan_Vector.vrm")]
    [InlineData("kai-scout", "Kai_Scout.vrm")]
    [InlineData("nova-celestia", "Nova_Celestia.vrm")]
    [InlineData("rehan-regent", "Rehan_Regent.vrm")]
    [InlineData("sage-oracle", "Sage_Oracle.vrm")]
    [InlineData("scarlett-velvet", "Scarlett_Velvet.vrm")]
    [InlineData("vela-prism", "Vela.vrm")]
    [InlineData("zara-kitty", "Zara_Kitty.vrm")]
    public void Every_signature_character_has_its_own_eye_glow_for_the_muted_red(string folder, string file)
    {
        var model = AvatarModel.Load(File.ReadAllBytes(Path.Combine(Repo(), "art", "characters3d", folder, "source", file)));
        Assert.NotEmpty(model.EyeMaterials);
        // the eye copies are used by eye meshes only, and nothing else lost its material
        var eyeNodes = model.Primitives.Where(p => model.EyeMaterials.Contains(p.Material)).Select(p => model.Nodes[p.Node].Name).Distinct().ToList();
        Assert.All(eyeNodes, n => Assert.Contains("eye", n, StringComparison.OrdinalIgnoreCase));
        Assert.All(model.Primitives, p => Assert.InRange(p.Material, 0, model.Materials.Length - 1));
    }

    [Fact]
    public void Scarlett_has_her_own_behaviour_profile_without_idle_winks()
    {
        var p = BehaviourProfile.For("flirtatious");
        Assert.Equal("flirtatious", p.Name);
        Assert.DoesNotContain(p.Gestures.Keys, g => g is Gesture.Wink or Gesture.BlowKiss or Gesture.HandToHeart);
    }
}
