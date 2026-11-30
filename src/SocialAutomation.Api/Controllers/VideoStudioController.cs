using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SocialAutomation.Api.Filters;
using SocialAutomation.Application.Common.Interfaces;

namespace SocialAutomation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/content/videos")]
public sealed class VideoStudioController(
    IConfiguration configuration, IWebHostEnvironment environment, ITenantContext tenant,
    ILogger<VideoStudioController> logger) : ControllerBase
{
    private const int MaximumBytes = 64 * 1024 * 1024;
    private static readonly SemaphoreSlim RenderSlots = new(2);

    private string MediaDirectory => Path.GetFullPath(configuration["ContentMedia:Directory"]
        ?? Path.Combine(environment.ContentRootPath, "content-media"));

    [HttpPost]
    [RequirePermission("content.create")]
    [RequestSizeLimit(MaximumBytes + 65536)]
    public async Task<IActionResult> Render(
        IFormFile file, [FromForm] int startSeconds, [FromForm] int durationSeconds,
        [FromForm] string? subtitles, [FromForm] string format, [FromForm] bool normalizeAudio, CancellationToken ct)
    {
        var tenantId = tenant.TenantId;
        if (tenantId == Guid.Empty) return Forbid();

        if (startSeconds is < 0 or > 3600 || durationSeconds is < 1 or > 90 ||
            format is not ("vertical" or "landscape" or "square" or "portrait") || subtitles?.Length > 16000 ||
            file.Length is < 12 or > MaximumBytes)
            return BadRequest(new { error = "Use um vídeo MP4 ou MOV de até 64 MB, um corte de 1 a 90 segundos e legendas SRT de até 16 mil caracteres." });

        await using var input = file.OpenReadStream();
        var header = new byte[12];
        await input.ReadExactlyAsync(header, ct);
        if (!header.AsSpan(4, 4).SequenceEqual("ftyp"u8))
            return BadRequest(new { error = "Selecione um arquivo MP4 ou MOV compatível." });

        if (!await RenderSlots.WaitAsync(0, ct))
            return StatusCode(429, new { error = "O estúdio está ocupado. Tente novamente em instantes." });

        var id = Guid.NewGuid();
        var jobDirectory = Path.Combine(TenantDirectory(tenantId), "render-" + id.ToString("N"));
        try
        {
            Directory.CreateDirectory(jobDirectory);
            await using (var source = System.IO.File.Create(Path.Combine(jobDirectory, "input.mp4")))
            {
                await source.WriteAsync(header, ct);
                await input.CopyToAsync(source, ct);
            }

            var (width, height) = format switch
            {
                "vertical" => (720, 1280),
                "square" => (720, 720),
                "portrait" => (720, 900),
                _ => (1280, 720)
            };
            var filters = $"scale={width}:{height}:force_original_aspect_ratio=decrease,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps=30";
            if (!string.IsNullOrWhiteSpace(subtitles))
            {
                await System.IO.File.WriteAllTextAsync(Path.Combine(jobDirectory, "captions.srt"), subtitles, Encoding.UTF8, ct);
                filters += ",subtitles=captions.srt";
            }

            var startInfo = new ProcessStartInfo(configuration["VideoStudio:FFmpegPath"] ?? "ffmpeg")
            {
                WorkingDirectory = jobDirectory,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            string[] arguments = [
                "-nostdin", "-hide_banner", "-loglevel", "error", "-xerror", "-filter_threads", "1",
                "-progress", "pipe:1",
                "-ss", startSeconds.ToString(CultureInfo.InvariantCulture), "-protocol_whitelist", "file",
                "-f", "mov", "-threads", "2", "-enable_drefs", "0", "-use_absolute_path", "0", "-i", "input.mp4",
                "-t", durationSeconds.ToString(CultureInfo.InvariantCulture), "-map", "0:v:0", "-map", "0:a:0?",
                "-map_metadata", "-1", "-map_chapters", "-1", "-vf", filters,
                "-c:v", "libx264", "-threads", "2", "-preset", "veryfast", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-movflags", "+faststart"
            ];
            foreach (var argument in arguments)
                startInfo.ArgumentList.Add(argument);
            if (normalizeAudio)
            {
                startInfo.ArgumentList.Add("-af");
                startInfo.ArgumentList.Add("loudnorm=I=-16:TP=-1.5:LRA=11,aresample=48000");
            }
            startInfo.ArgumentList.Add("output.mp4");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("FFmpeg indisponível.");
            var errors = process.StandardError.ReadToEndAsync();
            var progress = process.StandardOutput.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }

            await errors;
            var output = await progress;
            var hasFrames = output.Split('\n').Any(line => line.StartsWith("frame=", StringComparison.Ordinal)
                && int.TryParse(line.AsSpan(6).Trim(), out var frames) && frames > 0);
            if (process.ExitCode != 0 || !hasFrames)
                return UnprocessableEntity(new { error = "Não foi possível renderizar o corte. Verifique o vídeo, o ponto inicial e o formato SRT." });

            System.IO.File.Move(Path.Combine(jobDirectory, "output.mp4"), VideoPath(tenantId, id));
            var relativeUrl = Url.ActionLink(nameof(Get), values: new { tenantId, id }, protocol: Request.Scheme);
            var publicApi = configuration["App:PublicApiUrl"]?.TrimEnd('/');
            var publicUrl = Uri.TryCreate(publicApi, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo)
                ? $"{publicApi}/api/content/videos/{tenantId:D}/{id:D}.mp4"
                : null;
            return Ok(new { success = true, data = new { url = publicUrl ?? relativeUrl, publicUrl } });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return StatusCode(504, new { error = "O vídeo excedeu o tempo de processamento. Tente um clipe menor." });
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            logger.LogError(ex, "Não foi possível iniciar o FFmpeg.");
            return StatusCode(503, new { error = "O editor de vídeo está indisponível." });
        }
        finally
        {
            try
            {
                if (Directory.Exists(jobDirectory))
                    Directory.Delete(jobDirectory, recursive: true);
            }
            finally
            {
                RenderSlots.Release();
            }
        }
    }

    [HttpGet("{tenantId:guid}/{id:guid}.mp4")]
    [AllowAnonymous]
    public IActionResult Get(Guid tenantId, Guid id)
    {
        var path = VideoPath(tenantId, id);
        if (!System.IO.File.Exists(path)) return NotFound();

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return PhysicalFile(path, "video/mp4", enableRangeProcessing: true);
    }

    private string TenantDirectory(Guid tenantId) => Path.Combine(MediaDirectory, "videos", tenantId.ToString("D"));

    private string VideoPath(Guid tenantId, Guid id) => Path.Combine(TenantDirectory(tenantId), $"{id:D}.mp4");
}
