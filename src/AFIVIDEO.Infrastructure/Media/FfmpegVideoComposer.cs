using System.Globalization;
using System.Text;
using AFIVIDEO.Core.Editing;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Infrastructure.Processes;
using AFIVIDEO.Infrastructure.Storage;

namespace AFIVIDEO.Infrastructure.Media;

public sealed class FfmpegVideoComposer(AppPaths paths, ITtsService tts, ISoundLibrary? sounds = null,
    IStickerLibrary? stickers = null) : IVideoComposer
{
    private const int SampleRate = 48000;
    private const int SamplesPerFrame = SampleRate / EditPlanner.Fps;
    private readonly EncoderSelector _encoders = new(paths);

    public async Task<string> ComposeAsync(Project project, ScriptVariant script, int index,
        IProgress<WorkProgress> progress, CancellationToken ct)
    {
        var clips = project.Clips.Where(c => c.Duration >= 0.5 && File.Exists(c.Path)).ToList();
        if (clips.Count == 0)
            throw new UserException("Chưa có nguyên liệu video nào dùng được. Thêm video ở bước 2.");
        var sentences = ScriptText.Sentences(script.Text);
        if (sentences.Count == 0)
            throw new UserException("Kịch bản đang trống.");

        var encoder = await _encoders.GetAsync(ct).ConfigureAwait(false);
        var work = Path.Combine(paths.Temp, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            // 1. Giọng đọc: thời lượng đo được là chuẩn cho toàn bộ video.
            var ttsVoice = project.Render.TtsVoice();
            var readsTags = project.Render.VoiceReadsAudioTags();
            var timed = new List<TimedSentence>();
            var voice = Path.Combine(work, "voice.raw");
            await using (var output = File.Create(voice))
            {
                for (var i = 0; i < sentences.Count; i++)
                {
                    progress.Report(new(30.0 * i / sentences.Count, $"Đọc câu {i + 1}/{sentences.Count}"));
                    // Thẻ cảm xúc [..] chỉ gửi cho giọng hiểu được; phụ đề luôn bỏ thẻ.
                    var spoken = readsTags ? sentences[i] : ScriptText.StripTags(sentences[i]);
                    var wav = await tts.SynthesizeAsync(spoken, ttsVoice, ct).ConfigureAwait(false);
                    var samples = await ProcessVoiceAsync(wav, project.Render, ct).ConfigureAwait(false);
                    var frames = Math.Max(1, (int)Math.Ceiling(samples.Length / 2.0 / SamplesPerFrame));
                    await output.WriteAsync(samples, ct).ConfigureAwait(false);
                    await output.WriteAsync(new byte[frames * SamplesPerFrame * 2 - samples.Length], ct).ConfigureAwait(false);
                    timed.Add(new TimedSentence(ScriptText.StripTags(sentences[i]), frames));
                }
            }

            // 2. Chọn cảnh rồi chuẩn hóa từng cảnh.
            var seed = HashCode(project.Id, script.Id, index);
            var shots = EditPlanner.Plan([.. timed.Select(t => t.Frames)], clips, project.Render, project.UseBaskets, seed);
            var done = 0;
            await Parallel.ForEachAsync(Enumerable.Range(0, shots.Count),
                new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct }, async (i, token) =>
                {
                    await RenderShotAsync(shots[i], project.Render, encoder, Path.Combine(work, $"shot{i}.mp4"), token).ConfigureAwait(false);
                    var n = Interlocked.Increment(ref done);
                    progress.Report(new(30 + 45.0 * n / shots.Count, $"Dựng cảnh {n}/{shots.Count}"));
                }).ConfigureAwait(false);

            // 3. Hiệu ứng âm thanh theo lời đọc và điểm cắt cảnh.
            var cues = await PlanSfxAsync(project.Render, timed, shots, seed, ct).ConfigureAwait(false);
            var sticker = await PlanStickerAsync(project.Render, timed, ct).ConfigureAwait(false);

            // 4. Ghép, phụ đề, âm thanh.
            progress.Report(new(78, "Ghép video"));
            if (project.Render.SubtitlesEnabled)
                await File.WriteAllTextAsync(Path.Combine(work, "sub.ass"),
                    SubtitleBuilder.Build(timed, project.Render.SubtitleStyle), ct).ConfigureAwait(false);

            var watermark = await PrepareWatermarkAsync(project.Render, work, seed, ct).ConfigureAwait(false);

            var totalFrames = timed.Sum(t => t.Frames);
            var temp = Path.Combine(work, "final.mp4");
            await ProcessRunner.RunCheckedAsync(paths.Ffmpeg,
                JoinArguments(shots, totalFrames, project.Render.SubtitlesEnabled, encoder, cues, sticker, watermark), ct, work).ConfigureAwait(false);

            progress.Report(new(97, "Kiểm tra kết quả"));
            await VerifyAsync(temp, totalFrames, ct).ConfigureAwait(false);

            var folder = paths.Renders(project.Id);
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, $"video-{DateTime.Now:yyyyMMdd-HHmmss}-{index + 1:00}.mp4");
            File.Move(temp, target, overwrite: true);
            WriteRenderInfo(target, project, script);
            progress.Report(new(100, "Xong"));
            return target;
        }
        finally
        {
            await CleanAsync(work).ConfigureAwait(false);
        }
    }

    /// <summary>Ghi kèm video: dự án, sản phẩm, kịch bản đã dùng (để lên lịch đăng TikTok và gắn đúng sản phẩm).</summary>
    private static void WriteRenderInfo(string video, Project project, ScriptVariant script)
    {
        try
        {
            var info = new RenderInfo(project.Id, project.Name, project.Product.Name, script.Id, script.Text);
            File.WriteAllText(Path.ChangeExtension(video, ".json"), System.Text.Json.JsonSerializer.Serialize(info));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Thiếu file này thì lúc quét sẽ lấy thông tin từ dự án; không làm hỏng video vừa dựng.
        }
    }

    private async Task<IReadOnlyList<SfxCue>> PlanSfxAsync(RenderConfig config, IReadOnlyList<TimedSentence> timed,
        IReadOnlyList<Shot> shots, int seed, CancellationToken ct)
    {
        if (!config.SfxEnabled || sounds is null)
            return [];
        var all = await sounds.ListAsync(ct).ConfigureAwait(false);
        var chosen = config.SfxMode == SfxMode.All ? all : [.. all.Where(s => config.SfxSelected.Contains(s.Id))];
        // 50% tương ứng khoảng -9 dB so với đỉnh, nhỏ hơn giọng đọc.
        return SfxPlanner.Plan(timed, shots, chosen, Math.Clamp(config.SfxVolume, 0, 100) / 100.0 * 0.7, seed ^ 0x5F3759DF);
    }

    private async Task<StickerPlan?> PlanStickerAsync(RenderConfig config, IReadOnlyList<TimedSentence> timed, CancellationToken ct)
    {
        if (!config.StickerEnabled || stickers is null)
            return null;
        var all = await stickers.ListAsync(ct).ConfigureAwait(false);
        // Nhãn đã chọn bị xóa thì dùng mẫu đầu tiên thay vì bỏ trống.
        var chosen = all.FirstOrDefault(s => s.Id == config.StickerId) ?? all.FirstOrDefault();
        if (chosen is null)
            return null;
        var (width, height) = StickerLibrary.ReadPngSize(chosen.Path);
        return StickerPlanner.Plan(config, timed, chosen.Path, width, height);
    }

    public const int WatermarkMaxLength = 40;

    /// <summary>
    /// Chuẩn bị chữ chống lấy video: ghi chữ ra wm.txt và chép font có dấu tiếng Việt thành wm.ttf trong thư mục làm việc,
    /// để bộ lọc không phải escape chữ hay đường dẫn. Trả về null khi tắt.
    /// </summary>
    private static async Task<string?> PrepareWatermarkAsync(RenderConfig config, string work, int seed, CancellationToken ct)
    {
        var text = config.WatermarkText.Trim();
        if (!config.WatermarkEnabled || text.Length == 0)
            return null;
        var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var font = new[] { "arialbd.ttf", "segoeuib.ttf", "arial.ttf", "segoeui.ttf" }.Select(f => Path.Combine(fonts, f)).FirstOrDefault(File.Exists)
            ?? throw new UserException("Không tìm thấy font Arial hoặc Segoe UI trong Windows để vẽ chữ chống lấy video.");
        File.Copy(font, Path.Combine(work, "wm.ttf"), overwrite: true);
        var oneLine = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        await File.WriteAllTextAsync(Path.Combine(work, "wm.txt"), oneLine[..Math.Min(oneLine.Length, WatermarkMaxLength)],
            new UTF8Encoding(false), ct).ConfigureAwait(false);
        return WatermarkFilter(seed);
    }

    /// <summary>
    /// Chữ trắng mờ (35%) viền tối nhẹ, trôi liên tục theo hai dao động sin có tần số lệch nhau nên đường đi
    /// trông ngẫu nhiên và quét gần khắp khung; tốc độ và pha lấy theo seed nên mỗi video một đường khác.
    /// </summary>
    internal static string WatermarkFilter(int seed)
    {
        var r = new Random(seed ^ 0x3C6EF372);
        var sx = 0.35 + r.NextDouble() * 0.25;   // rad/giây: đi hết bề ngang trong khoảng 5-9 giây
        var sy = 0.21 + r.NextDouble() * 0.17;
        var px = r.NextDouble() * 2 * Math.PI;
        var py = r.NextDouble() * 2 * Math.PI;
        var x = $"(w-text_w)*(0.5+0.5*sin(t*{Num(sx)}+{Num(px)}))";
        var y = $"h*0.06+(h*0.88-text_h)*(0.5+0.5*sin(t*{Num(sy)}+{Num(py)}))";
        return "drawtext=fontfile=wm.ttf:textfile=wm.txt:expansion=none:fontsize=46:fontcolor=white@0.35"
            + $":borderw=2:bordercolor=black@0.18:x='{x}':y='{y}'";
    }

    /// <summary>Windows có thể nhả file chậm sau khi tắt FFmpeg nên thử lại vài lần.</summary>
    private static async Task CleanAsync(string folder)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Cắt lặng hai đầu, chỉnh tốc độ, chèn khoảng nghỉ; trả về PCM 16-bit mono 48 kHz.</summary>
    private async Task<byte[]> ProcessVoiceAsync(string wav, RenderConfig config, CancellationToken ct)
    {
        const string trim = "silenceremove=start_periods=1:start_threshold=-45dB:start_silence=0.03";
        var filters = new List<string> { trim, "areverse", trim, "areverse" };
        if (config.JumpCut)
            filters.Add("silenceremove=stop_periods=-1:stop_duration=0.25:stop_threshold=-40dB:stop_silence=0.1");
        filters.Add("atempo=" + Num(Math.Clamp(config.VoiceSpeed, 0.85, 1.3)));
        filters.Add("apad=pad_dur=" + (config.JumpCut ? "0.05" : "0.18"));

        var raw = Path.Combine(paths.Temp, Guid.NewGuid().ToString("N") + ".raw");
        try
        {
            await ProcessRunner.RunCheckedAsync(paths.Ffmpeg,
                ["-v", "error", "-i", wav, "-af", string.Join(',', filters), "-ac", "1", "-ar", "48000", "-f", "s16le", raw], ct).ConfigureAwait(false);
            return await File.ReadAllBytesAsync(raw, ct).ConfigureAwait(false);
        }
        finally { File.Delete(raw); }
    }

    private Task RenderShotAsync(Shot shot, RenderConfig config, string encoder, string output, CancellationToken ct)
    {
        var duration = (double)shot.TotalFrames / EditPlanner.Fps;
        // Không đọc quá điểm cuối của cảnh đã tách; thiếu thì giữ khung cuối.
        var available = Math.Min(duration, shot.Clip.Start + shot.Clip.Duration - shot.SourceStart);
        return ProcessRunner.RunCheckedAsync(paths.Ffmpeg,
            ["-v", "error", "-y", "-ss", Num(shot.SourceStart), "-t", Num(available), "-i", shot.Clip.Path, "-an",
             "-filter_complex", ShotFilter(shot, config), "-map", "[out]",
             "-frames:v", shot.TotalFrames.ToString(CultureInfo.InvariantCulture),
             .. Encode(encoder, "18M"), output], ct);
    }

    internal static string ShotFilter(Shot shot, RenderConfig config)
    {
        var n = shot.TotalFrames;
        var sb = new StringBuilder("[0:v]fps=30,");
        // Thu nhỏ trước khi đổi HDR sang SDR cho nhanh.
        if (shot.Clip.IsHdr)
            sb.Append("scale=1920:1920:force_original_aspect_ratio=decrease:force_divisible_by=2,").Append(FfmpegMediaService.TonemapFilter).Append(',');
        sb.Append("format=yuv420p,setsar=1");

        const string cover = "scale=1080:1920:force_original_aspect_ratio=increase:force_divisible_by=2,crop=1080:1920";
        const string fit = "scale=1080:1920:force_original_aspect_ratio=decrease:force_divisible_by=2";
        switch (config.Layout)
        {
            case VideoLayout.BlurBackground:
                sb.Append($",split[a][b];[a]{cover},scale=270:480,gblur=sigma=12,scale=1080:1920[bg];[b]{fit}[fg];[bg][fg]overlay=(W-w)/2:(H-h)/2");
                break;
            case VideoLayout.FitBlack:
                sb.Append($",{fit},pad=1080:1920:(ow-iw)/2:(oh-ih)/2");
                break;
            default:
                sb.Append(',').Append(cover);
                break;
        }
        // Giữ khung cuối nếu nguồn hơi ngắn.
        sb.Append(",tpad=stop_mode=clone:stop_duration=").Append(Num((double)n / EditPlanner.Fps + 1));

        var from = shot.Zoom;
        var to = shot.Zoom;
        if (config.KenBurns)
            (from, to) = shot.ZoomIn ? (shot.Zoom, shot.Zoom + 0.06) : (shot.Zoom + 0.06, shot.Zoom);
        if (from != 1.0 || to != 1.0)
        {
            var z = $"({Num(from)}+{Num(to - from)}*on/{n})";
            sb.Append($",scale=1620:2880,zoompan=z='{z}':x='iw/2-iw/zoom/2':y='ih/2-ih/zoom/2':d=1:s=1080x1920:fps=30");
        }
        return sb.Append(",setsar=1,format=nv12[out]").ToString();
    }

    internal static List<string> JoinArguments(IReadOnlyList<Shot> shots, int totalFrames, bool subtitles, string encoder,
        IReadOnlyList<SfxCue>? cues = null, StickerPlan? sticker = null, string? watermark = null)
    {
        // Phụ đề rồi chữ chống lấy video, cả hai nằm dưới nhãn dán.
        var overlays = (subtitles ? "ass=sub.ass," : "") + (watermark is null ? "" : watermark + ",");
        cues ??= [];
        var args = new List<string> { "-v", "error", "-y" };
        for (var i = 0; i < shots.Count; i++)
            args.AddRange(["-i", $"shot{i}.mp4"]);
        args.AddRange(["-f", "s16le", "-ar", "48000", "-ac", "1", "-i", "voice.raw"]);
        foreach (var cue in cues)
            args.AddRange(["-i", cue.Sound.Path]);
        if (sticker is not null)
            args.AddRange(["-loop", "1", "-framerate", "30", "-t", Num(totalFrames / (double)EditPlanner.Fps + 1), "-i", sticker.Path]);

        var filter = new StringBuilder();
        for (var i = 0; i < shots.Count; i++)
            filter.Append($"[{i}:v]settb=1/30,setpts=N,format=yuv420p[v{i}];");

        var current = "v0";
        var position = 0;
        for (var i = 1; i < shots.Count; i++)
        {
            position += shots[i - 1].Frames;
            var next = $"x{i}";
            if (shots[i - 1].TransitionOut is { } transition)
                filter.Append($"[{current}][v{i}]xfade=transition={transition}:duration={Num((double)EditPlanner.TransitionFrames / EditPlanner.Fps)}:offset={Num((double)position / EditPlanner.Fps)}[{next}];");
            else
                filter.Append($"[{current}][v{i}]concat=n=2:v=1:a=0,settb=1/30[{next}];");
            current = next;
        }
        // Dùng tên file tương đối trong thư mục làm việc nên không cần escape đường dẫn.
        if (sticker is null)
            filter.Append($"[{current}]{overlays}format=nv12[v];");
        else
        {
            filter.Append($"[{current}]{overlays}format=yuv420p[base];");
            filter.Append(StickerFilter(sticker, shots.Count + 1 + cues.Count));
        }
        var voice = shots.Count;
        if (cues.Count == 0)
        {
            filter.Append($"[{voice}:a]loudnorm=I=-14:TP=-1.5:LRA=11,aresample=48000,apad[a]");
        }
        else
        {
            // Chuẩn hóa giọng trước, rồi đặt từng hiệu ứng đúng mốc và trộn; limiter chống vỡ tiếng.
            filter.Append($"[{voice}:a]loudnorm=I=-14:TP=-1.5:LRA=11,aresample=48000[vo];");
            var labels = new StringBuilder("[vo]");
            for (var j = 0; j < cues.Count; j++)
            {
                var delay = (long)Math.Round(cues[j].Frame * 1000.0 / EditPlanner.Fps);
                filter.Append($"[{voice + 1 + j}:a]aformat=sample_rates=48000:channel_layouts=mono,volume={Num(cues[j].Gain)},adelay={delay}:all=1[s{j}];");
                labels.Append($"[s{j}]");
            }
            filter.Append($"{labels}amix=inputs={cues.Count + 1}:duration=first:normalize=0,alimiter=limit=0.89:level=false,apad[a]");
        }

        args.AddRange(["-filter_complex", filter.ToString(), "-map", "[v]", "-map", "[a]",
            "-frames:v", totalFrames.ToString(CultureInfo.InvariantCulture),
            "-t", Num((double)totalFrames / EditPlanner.Fps), .. Encode(encoder, "10M"),
            "-c:a", "aac", "-b:a", "192k", "-ac", "2", "-movflags", "+faststart", "final.mp4"]);
        return args;
    }

    /// <summary>Thu phóng, xoay, hiện dần rồi phủ nhãn dán; chuyển động tính theo t (giây) ngay trong FFmpeg.</summary>
    internal static string StickerFilter(StickerPlan s, int input)
    {
        var start = Num(s.StartFrame / (double)EditPlanner.Fps);
        var end = Num(s.EndFrame / (double)EditPlanner.Fps);
        var a = Num(s.Angle);
        var prep = new StringBuilder($"[{input}:v]format=rgba,scale={s.Width}:{s.Height}");
        if (s.Angle != 0)
            prep.Append($",rotate={a}:ow='rotw({a})':oh='roth({a})':c=none");
        prep.Append($",fade=t=in:st={start}:d=0.25:alpha=1[stk];");

        var local = $"(t-{start})";
        var amp = Num(s.Amplitude);
        string ox = "0", oy = "0";
        var enable = $"between(t,{start},{end})";
        switch (s.Motion)
        {
            case StickerMotion.Bounce: // nhảy về phía mũi tên chỉ, 2 lần mỗi giây
                var bounce = $"{amp}*abs(sin(2*PI*{local}))";
                (ox, oy) = ($"{Num(s.DirX)}*{bounce}", $"{Num(s.DirY)}*{bounce}");
                break;
            case StickerMotion.Shake: // lắc ngang hướng mũi tên từng nhịp ngắn
                var shake = $"{amp}*0.45*sin(2*PI*6*{local})*lt(mod({local},1.2),0.45)";
                (ox, oy) = ($"{Num(-s.DirY)}*{shake}", $"{Num(s.DirX)}*{shake}");
                break;
            case StickerMotion.Blink:
                enable += $"*lt(mod({local},0.8),0.55)";
                break;
        }
        var x = $"{Num(s.CenterX)}-w/2+{ox}";
        var y = $"{Num(s.CenterY)}-h/2+{oy}";
        return prep + $"[base][stk]overlay=x='{x}':y='{y}':enable='{enable}':eval=frame,format=nv12[v];";
    }

    private static string[] Encode(string encoder, string bitrate) =>
        ["-c:v", encoder, "-b:v", bitrate, "-g", "60", "-r", "30", "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709"];

    private async Task VerifyAsync(string file, int totalFrames, CancellationToken ct)
    {
        var result = await ProcessRunner.RunCheckedAsync(paths.Ffprobe,
            ["-v", "error", "-count_packets", "-show_entries", "stream=codec_type,width,height,nb_read_packets", "-of", "csv=p=0", file], ct).ConfigureAwait(false);
        var video = result.Output.Split('\n').FirstOrDefault(l => l.StartsWith("video", StringComparison.Ordinal))?.Trim().Split(',');
        var hasAudio = result.Output.Contains("audio", StringComparison.Ordinal);
        if (video is not ["video", "1080", "1920", var packets, ..] || !hasAudio
            || Math.Abs(int.Parse(packets, CultureInfo.InvariantCulture) - totalFrames) > 1)
            throw new InvalidOperationException($"Video xuất ra không đạt kiểm tra: {result.Output.Trim()} (cần {totalFrames} khung hình).");
    }

    /// <summary>Seed ổn định giữa các lần chạy (HashCode của .NET thì không).</summary>
    private static int HashCode(Guid project, Guid script, int index)
    {
        var bytes = project.ToByteArray().Concat(script.ToByteArray()).Concat(BitConverter.GetBytes(index)).ToArray();
        return BitConverter.ToInt32(System.Security.Cryptography.SHA256.HashData(bytes));
    }

    private static string Num(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
