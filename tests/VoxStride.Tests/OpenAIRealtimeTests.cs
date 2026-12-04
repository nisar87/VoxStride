using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Live;
using VoxStride.Core.Ux;
using VoxStride.Providers;
using Xunit;

namespace VoxStride.Tests;

/// <summary>
/// OpenAI Realtime as a second live service (owner request 2026-12-05): message shapes, audio conversion, and the event
/// order the companion relies on — the user's words before any tool call or turn end, exactly as with Gemini Live.
/// </summary>
public sealed class OpenAIRealtimeTests
{
    private static readonly LiveSetup Setup = new("Be friendly.", [Fixtures.FreeSpace], "marin", true, null);

    [Fact]
    public void Session_update_carries_audio_formats_vad_timing_voice_tools_and_transcription()
    {
        var j = JsonNode.Parse(OpenAIRealtimeCodec.SessionUpdate("gpt-realtime-2.1", Setup, "gpt-transcribe"))!;
        Assert.Equal("session.update", j["type"]!.GetValue<string>());
        var s = j["session"]!;
        Assert.Equal("realtime", s["type"]!.GetValue<string>());
        Assert.Equal("gpt-realtime-2.1", s["model"]!.GetValue<string>());
        Assert.Equal("audio", s["output_modalities"]![0]!.GetValue<string>());
        Assert.Equal("Be friendly.", s["instructions"]!.GetValue<string>());
        var input = s["audio"]!["input"]!;
        Assert.Equal("audio/pcm", input["format"]!["type"]!.GetValue<string>());
        Assert.Equal(24000, input["format"]!["rate"]!.GetValue<int>());
        Assert.Equal("gpt-transcribe", input["transcription"]!["model"]!.GetValue<string>());
        Assert.Equal("server_vad", input["turn_detection"]!["type"]!.GetValue<string>());
        Assert.Equal(700, input["turn_detection"]!["silence_duration_ms"]!.GetValue<int>());   // same turn timing as Gemini Live
        Assert.Equal(200, input["turn_detection"]!["prefix_padding_ms"]!.GetValue<int>());
        Assert.True(input["turn_detection"]!["interrupt_response"]!.GetValue<bool>());
        Assert.Equal("marin", s["audio"]!["output"]!["voice"]!.GetValue<string>());
        Assert.Equal(24000, s["audio"]!["output"]!["format"]!["rate"]!.GetValue<int>());
        var tool = s["tools"]![0]!;
        Assert.Equal("function", tool["type"]!.GetValue<string>());
        Assert.Equal("system_get_free_space", tool["name"]!.GetValue<string>());
        Assert.NotNull(tool["parameters"]);
        Assert.Equal("auto", s["tool_choice"]!.GetValue<string>());
    }

    [Fact]
    public void Tool_outputs_images_text_and_truncation_have_the_documented_shapes()
    {
        var output = JsonNode.Parse(OpenAIRealtimeCodec.FunctionOutput(new LiveToolResponse("call_1", "x", new JsonObject { ["outcome"] = "success" })))!;
        Assert.Equal("conversation.item.create", output["type"]!.GetValue<string>());
        Assert.Equal("function_call_output", output["item"]!["type"]!.GetValue<string>());
        Assert.Equal("call_1", output["item"]!["call_id"]!.GetValue<string>());
        Assert.Equal("success", JsonNode.Parse(output["item"]!["output"]!.GetValue<string>())!["outcome"]!.GetValue<string>());
        var image = JsonNode.Parse(OpenAIRealtimeCodec.Image([1, 2, 3], "image/png"))!["item"]!["content"]![0]!;
        Assert.Equal("input_image", image["type"]!.GetValue<string>());
        Assert.StartsWith("data:image/png;base64,", image["image_url"]!.GetValue<string>());
        var text = JsonNode.Parse(OpenAIRealtimeCodec.Text("hi"))!["item"]!;
        Assert.Equal("user", text["role"]!.GetValue<string>());
        Assert.Equal("input_text", text["content"]![0]!["type"]!.GetValue<string>());
        var cut = JsonNode.Parse(OpenAIRealtimeCodec.Truncate("item_9", 1234))!;
        Assert.Equal("conversation.item.truncate", cut["type"]!.GetValue<string>());
        Assert.Equal(1234, cut["audio_end_ms"]!.GetValue<int>());
    }

    [Fact]
    public void Parse_reads_audio_transcripts_function_calls_usage_and_errors()
    {
        var audio = OpenAIRealtimeCodec.Parse("""{"type":"response.output_audio.delta","item_id":"i1","delta":"AAABAA=="}""");
        var a = Assert.IsType<LiveAudio>(audio.Event);
        Assert.Equal(24000, a.SampleRate);
        Assert.Equal(4, a.Pcm.Length);
        Assert.Equal("Hello", Assert.IsType<LiveOutputText>(OpenAIRealtimeCodec.Parse("""{"type":"response.output_audio_transcript.delta","delta":"Hello"}""").Event).Text);
        var done = OpenAIRealtimeCodec.Parse("""
            {"type":"response.done","response":{"status":"completed","output":[
              {"type":"function_call","call_id":"c1","name":"apps_launch","arguments":"{\"name\":\"Paint\"}"},
              {"type":"message"}],
             "usage":{"input_tokens":100,"output_tokens":40,"input_token_details":{"audio_tokens":70},"output_token_details":{"audio_tokens":30}}}}
            """);
        var call = Assert.Single(done.Calls!);
        Assert.Equal("c1", call.Id);
        Assert.Equal("apps_launch", call.Name);
        Assert.Equal("Paint", call.Args["name"]!.GetValue<string>());
        Assert.Equal(100, done.Usage!.InputTokens);
        Assert.Equal(30, done.Usage!.AudioOutputTokens);
        var err = OpenAIRealtimeCodec.Parse("""{"type":"error","error":{"code":"invalid_value","message":"bad model","param":"session.audio.input.transcription.model"}}""");
        Assert.Contains("bad model", err.ErrorMessage);
        Assert.Contains("transcription", err.ErrorParam);
        Assert.Equal("", OpenAIRealtimeCodec.Parse("not json").Type);
    }

    [Fact]
    public void Resampler_makes_three_samples_for_every_two_and_is_seamless_across_chunks()
    {
        static byte[] Pcm(params short[] v) { var b = new byte[v.Length * 2]; for (var i = 0; i < v.Length; i++) { b[2 * i] = (byte)v[i]; b[2 * i + 1] = (byte)(v[i] >> 8); } return b; }
        static short[] Samples(byte[] b) { var s = new short[b.Length / 2]; for (var i = 0; i < s.Length; i++) s[i] = (short)(b[2 * i] | (b[2 * i + 1] << 8)); return s; }
        var ramp = Enumerable.Range(0, 3200).Select(i => (short)(i * 3 - 4000)).ToArray();     // 0.2 s at 16 kHz
        var whole = Samples(new Pcm16kTo24k().Convert(Pcm(ramp)));
        Assert.InRange(whole.Length, 4798, 4800);                                                // 3:2
        var chunked = new Pcm16kTo24k();
        var parts = new List<short>();
        for (var i = 0; i < ramp.Length; i += 320) parts.AddRange(Samples(chunked.Convert(Pcm(ramp[i..Math.Min(ramp.Length, i + 320)]))));
        Assert.True(whole.SequenceEqual(parts), "chunked conversion must equal one-shot conversion (no clicks at chunk edges)");
        for (var i = 1; i < whole.Length; i++) Assert.InRange(whole[i] - whole[i - 1], 1, 3); // a ramp stays a smooth ramp
        var dc = Samples(new Pcm16kTo24k().Convert(Pcm(Enumerable.Repeat((short)1234, 320).ToArray())));
        Assert.All(dc, v => Assert.Equal(1234, v));
    }

    private static (OpenAIRealtimeTransport T, List<LiveServerEvent> Seen) Transport()
    {
        var t = new OpenAIRealtimeTransport("test-key");
        var seen = new List<LiveServerEvent>();
        t.Received += e => { lock (seen) seen.Add(e); };
        return (t, seen);
    }

    private static Task Feed(OpenAIRealtimeTransport t, string json) => t.HandleAsync(OpenAIRealtimeCodec.Parse(json), CancellationToken.None);

    [Fact]
    public async Task A_tool_call_waits_for_the_users_words_so_the_companion_sees_words_then_call_as_with_gemini()
    {
        var (t, seen) = Transport();
        await Feed(t, """{"type":"input_audio_buffer.committed","item_id":"u1"}""");
        await Feed(t, """{"type":"response.created"}""");
        await Feed(t, """{"type":"response.done","response":{"status":"completed","output":[{"type":"function_call","call_id":"c1","name":"apps_launch","arguments":"{}"}],"usage":{"input_tokens":10,"output_tokens":5}}}""");
        Assert.DoesNotContain(seen, e => e is LiveToolCall);                                     // held: the user's words aren't here yet
        await Feed(t, """{"type":"conversation.item.input_audio_transcription.completed","item_id":"u1","transcript":"open paint"}""");
        var kinds = seen.Select(e => e.GetType().Name).ToList();
        Assert.True(kinds.SequenceEqual(["LiveInputText", "LiveUsage", "LiveToolCall"]), string.Join(",", kinds));
        Assert.Equal("open paint", ((LiveInputText)seen[0]).Text);
        await t.DisposeAsync();
    }

    [Fact]
    public async Task Streamed_transcript_pieces_are_not_repeated_by_the_completed_event()
    {
        var (t, seen) = Transport();
        await Feed(t, """{"type":"input_audio_buffer.committed","item_id":"u1"}""");
        await Feed(t, """{"type":"conversation.item.input_audio_transcription.delta","item_id":"u1","delta":"open "}""");
        await Feed(t, """{"type":"conversation.item.input_audio_transcription.delta","item_id":"u1","delta":"paint"}""");
        await Feed(t, """{"type":"conversation.item.input_audio_transcription.completed","item_id":"u1","transcript":"open paint"}""");
        Assert.Equal("open paint", string.Concat(seen.OfType<LiveInputText>().Select(x => x.Text)));
        await t.DisposeAsync();
    }

    [Fact]
    public async Task The_end_of_the_reply_also_waits_for_the_words_and_is_released_after_the_wait_if_they_never_come()
    {
        var wait = OpenAIRealtimeTransport.TranscriptWait;
        OpenAIRealtimeTransport.TranscriptWait = TimeSpan.Zero;
        try
        {
            var (t, seen) = Transport();
            await Feed(t, """{"type":"input_audio_buffer.committed","item_id":"u1"}""");
            await Feed(t, """{"type":"response.done","response":{"status":"completed","output":[{"type":"message"}]}}""");
            // with a zero wait the end of the reply is released at once, without the words (never held forever)
            Assert.Contains(seen, e => e is LiveTurnComplete);
            await t.DisposeAsync();
        }
        finally { OpenAIRealtimeTransport.TranscriptWait = wait; }
        var (t2, seen2) = Transport();
        await Feed(t2, """{"type":"input_audio_buffer.committed","item_id":"u2"}""");
        await Feed(t2, """{"type":"response.done","response":{"status":"completed","output":[{"type":"message"}]}}""");
        Assert.DoesNotContain(seen2, e => e is LiveTurnComplete);                                // normal wait: still holding
        await Feed(t2, """{"type":"conversation.item.input_audio_transcription.failed","item_id":"u2"}""");
        Assert.Contains(seen2, e => e is LiveTurnComplete);                                      // a failed transcription releases it
        await t2.DisposeAsync();
    }

    [Fact]
    public async Task Talking_over_a_reply_interrupts_it_but_speech_with_no_reply_does_not_and_a_cancelled_reply_ends_no_turn()
    {
        var (t, seen) = Transport();
        await Feed(t, """{"type":"input_audio_buffer.speech_started"}""");
        Assert.DoesNotContain(seen, e => e is LiveInterrupted);                                  // nothing was being said
        await Feed(t, """{"type":"response.created"}""");
        await Feed(t, """{"type":"response.output_audio.delta","item_id":"a1","delta":"AAAAAAAAAAA="}""");
        await Feed(t, """{"type":"input_audio_buffer.speech_started"}""");
        Assert.Contains(seen, e => e is LiveInterrupted);
        await Feed(t, """{"type":"response.done","response":{"status":"cancelled","output":[]}}""");
        Assert.DoesNotContain(seen, e => e is LiveTurnComplete);                                 // the user's new words start the next turn
        await t.DisposeAsync();
    }

    [Fact]
    public async Task Usage_is_a_running_total_per_turn_like_gemini_and_restarts_after_the_turn_ends()
    {
        var (t, seen) = Transport();
        await Feed(t, """{"type":"response.done","response":{"status":"completed","output":[{"type":"function_call","call_id":"c1","name":"x","arguments":"{}"}],"usage":{"input_tokens":100,"output_tokens":10}}}""");
        await Feed(t, """{"type":"response.done","response":{"status":"completed","output":[{"type":"message"}],"usage":{"input_tokens":150,"output_tokens":20}}}""");
        await Feed(t, """{"type":"response.done","response":{"status":"completed","output":[{"type":"message"}],"usage":{"input_tokens":30,"output_tokens":5}}}""");
        var usage = seen.OfType<LiveUsage>().Select(u => u.InputTokens + u.OutputTokens).ToList();
        Assert.True(usage.SequenceEqual([110L, 280L, 35L]), string.Join(",", usage));            // 110, then 110+170, then a new turn
        await t.DisposeAsync();
    }

    [Fact]
    public void Auto_keeps_gemini_whenever_its_key_is_saved_and_openai_is_used_only_when_chosen_or_alone()
    {
        Assert.Equal(LiveService.Gemini, LivePrivacy.Choose("auto", hasGeminiKey: true, hasOpenAIKey: true));   // unchanged behaviour
        Assert.Equal(LiveService.Gemini, LivePrivacy.Choose(null, true, false));
        Assert.Equal(LiveService.OpenAI, LivePrivacy.Choose("auto", false, true));
        Assert.Equal(LiveService.OpenAI, LivePrivacy.Choose("openai", true, true));
        Assert.Equal(LiveService.Gemini, LivePrivacy.Choose("openai", true, false));   // chosen service has no key: the other one
        Assert.Equal(LiveService.None, LivePrivacy.Choose("gemini", false, false));
    }

    [Fact]
    public void Consent_for_google_never_covers_openai_and_the_gemini_texts_are_unchanged()
    {
        Assert.True(LivePrivacy.MayStream(LiveService.Gemini, LivePrivacy.ConsentVersion));
        Assert.False(LivePrivacy.MayStream(LiveService.OpenAI, 0));                                // Gemini consent is stored separately
        Assert.True(LivePrivacy.MayStream(LiveService.OpenAI, LivePrivacy.OpenAIConsentVersion));
        Assert.False(LivePrivacy.MayStream(LiveService.None, 99));
        Assert.Contains("sent to OpenAI", LivePrivacy.OpenAIConsentText);
        Assert.Contains("microphone audio is sent to Google Gemini", LivePrivacy.ConsentText);
        Assert.Equal(LivePrivacy.IndicatorText(LiveAudioIndicator.Sending), LivePrivacy.IndicatorText(LiveAudioIndicator.Sending, LiveService.Gemini));
        Assert.Contains("OpenAI", LivePrivacy.IndicatorText(LiveAudioIndicator.Sending, LiveService.OpenAI));
        Assert.Equal(LiveStart.UseClassic, LivePrivacy.Decide(LiveService.OpenAI, LiveTrigger.WakeWord, 0, false));
        Assert.Equal(LiveStart.Ask, LivePrivacy.Decide(LiveService.OpenAI, LiveTrigger.Explicit, 0, true));
    }

    [Fact]
    public void Gemini_instructions_are_unchanged_and_openai_points_web_lookups_at_the_browser_tools()
    {
        var gemini = LiveCompanion.BuildInstruction(new LiveOptions());
        Assert.Contains("Use the web search for anything current", gemini);
        Assert.DoesNotContain("There is no other web search", gemini);
        var openAI = LiveCompanion.BuildInstruction(new LiveOptions { WebSearch = false });
        Assert.DoesNotContain("Use the web search for anything current", openAI);
        Assert.Contains("browser_search", openAI);
    }
}
