using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace RemoteDesktop.Spike.H264;

/// <summary>
/// US22 — Spike H.264 so với MJPEG qua TCP thuần trong LAN.
/// <para>Host: FFmpeg <c>gdigrab</c> → <c>libx264 ultrafast zerolatency</c> (hoặc <c>mjpeg</c>) → MPEG-TS trên stdout → socket.</para>
/// <para>Controller: socket → stdin của <c>ffplay</c> (cờ độ trễ thấp) để hiển thị.</para>
/// Mỗi giây in KB/s và %CPU của tiến trình FFmpeg/ffplay để điền vào <c>docs/SPIKE-H264.md</c>.
/// Kênh spike dùng cổng riêng (mặc định 5003) và luồng byte thô — KHÔNG đổi giao thức 43 MessageType của Core.
/// </summary>
internal static class Program
{
    private const int DefaultPort = 5003;

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            PrintUsage();
            return 0;
        }

        try
        {
            var options = SpikeOptions.Parse(args);
            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };

            return options.Mode switch
            {
                "host" => await RunHostAsync(options, cts.Token),
                "controller" => await RunControllerAsync(options, cts.Token),
                _ => throw new ArgumentException($"Chế độ không hợp lệ: {options.Mode}")
            };
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"Lỗi tham số: {ex.Message}");
            PrintUsage();
            return 2;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (SocketException ex)
        {
            // SocketException kế thừa Win32Exception nên phải bắt trước.
            Console.Error.WriteLine($"Lỗi mạng: {ex.Message} — kiểm tra IP Host và tường lửa cổng 5003.");
            return 4;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Console.Error.WriteLine($"Không chạy được FFmpeg/ffplay ({ex.Message}). Cài FFmpeg và kiểm tra PATH hoặc dùng --ffmpeg/--ffplay.");
            return 3;
        }
    }

    private static async Task<int> RunHostAsync(SpikeOptions options, CancellationToken cancellationToken)
    {
        var listener = new TcpListener(IPAddress.Any, options.Port);
        listener.Start();
        Console.WriteLine($"[Host] Chờ Controller ở cổng {options.Port} · codec={options.Codec} · {options.Fps} FPS · scale={options.Scale}");
        try
        {
            using TcpClient client = await listener.AcceptTcpClientAsync(cancellationToken);
            client.NoDelay = true;
            Console.WriteLine($"[Host] Controller {client.Client.RemoteEndPoint} đã kết nối, khởi động FFmpeg...");

            ProcessStartInfo info = FfmpegArguments.CreateEncoder(options);
            Console.WriteLine($"[Host] {info.FileName} {string.Join(' ', info.ArgumentList)}");
            using Process ffmpeg = Process.Start(info)
                ?? throw new InvalidOperationException("Không khởi động được FFmpeg.");
            _ = PumpStderrAsync(ffmpeg, "ffmpeg");

            await using NetworkStream network = client.GetStream();
            await CopyWithStatsAsync(ffmpeg.StandardOutput.BaseStream, network, ffmpeg, "Host", cancellationToken);
            StopProcess(ffmpeg);
            return 0;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task<int> RunControllerAsync(SpikeOptions options, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Host))
        {
            throw new ArgumentException("Chế độ controller cần --host <IP Host>.");
        }

        using var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await client.ConnectAsync(options.Host, options.Port, timeout.Token);
        }

        Console.WriteLine($"[Controller] Đã kết nối {options.Host}:{options.Port}, mở ffplay...");
        ProcessStartInfo info = FfmpegArguments.CreatePlayer(options);
        Console.WriteLine($"[Controller] {info.FileName} {string.Join(' ', info.ArgumentList)}");
        using Process ffplay = Process.Start(info)
            ?? throw new InvalidOperationException("Không khởi động được ffplay.");
        _ = PumpStderrAsync(ffplay, "ffplay");

        await using NetworkStream network = client.GetStream();
        await CopyWithStatsAsync(network, ffplay.StandardInput.BaseStream, ffplay, "Controller", cancellationToken);
        StopProcess(ffplay);
        return 0;
    }

    /// <summary>Chép luồng byte và mỗi giây in KB/s + %CPU của tiến trình FFmpeg/ffplay.</summary>
    private static async Task CopyWithStatsAsync(
        Stream source,
        Stream destination,
        Process measured,
        string role,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[64 * 1024];
        long bytesThisSecond = 0;
        long totalBytes = 0;
        var window = Stopwatch.StartNew();
        var total = Stopwatch.StartNew();
        TimeSpan lastCpu = SafeCpu(measured);
        var kbSamples = new List<double>();
        var cpuSamples = new List<double>();

        while (!cancellationToken.IsCancellationRequested)
        {
            int read;
            try
            {
                read = await source.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                {
                    Console.WriteLine($"[{role}] Nguồn dữ liệu đã đóng.");
                    break;
                }

                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                await destination.FlushAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // Ctrl+C: vẫn in TỔNG KẾT bên dưới.
                break;
            }
            catch (IOException)
            {
                // Bên kia ngắt kết nối hoặc cửa sổ ffplay bị đóng — kết thúc bình thường, không văng lỗi.
                Console.WriteLine($"[{role}] Kết nối/tiến trình phía bên kia đã đóng.");
                break;
            }

            bytesThisSecond += read;
            totalBytes += read;

            if (window.Elapsed >= TimeSpan.FromSeconds(1))
            {
                TimeSpan cpu = SafeCpu(measured);
                double cpuPercent = SpikeMath.CpuPercent(cpu - lastCpu, window.Elapsed, Environment.ProcessorCount);
                double kbPerSecond = bytesThisSecond / 1024.0 / window.Elapsed.TotalSeconds;
                kbSamples.Add(kbPerSecond);
                cpuSamples.Add(cpuPercent);
                Console.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{role}] {total.Elapsed:mm\\:ss}  {kbPerSecond,8:0.0} KB/s  CPU {measured.ProcessName} {cpuPercent,5:0.0}%"));
                lastCpu = cpu;
                bytesThisSecond = 0;
                window.Restart();
            }
        }

        if (kbSamples.Count > 0)
        {
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"[{role}] TỔNG KẾT {total.Elapsed:mm\\:ss}: TB {kbSamples.Average():0.0} KB/s, " +
                $"CPU TB {cpuSamples.Average():0.0}% (max {cpuSamples.Max():0.0}%), tổng {totalBytes / 1024.0 / 1024.0:0.0} MB"));
        }
    }

    private static TimeSpan SafeCpu(Process process)
    {
        try
        {
            return process.HasExited ? TimeSpan.Zero : process.TotalProcessorTime;
        }
        catch (InvalidOperationException)
        {
            return TimeSpan.Zero;
        }
    }

    private static async Task PumpStderrAsync(Process process, string name)
    {
        string? line;
        while ((line = await process.StandardError.ReadLineAsync()) is not null)
        {
            Console.Error.WriteLine($"[{name}] {line}");
        }
    }

    private static void StopProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            US22 Spike H.264 — cần ffmpeg.exe (Host) và ffplay.exe (Controller) trong PATH hoặc --ffmpeg/--ffplay.

              Host:       dotnet run --project spike/H264Spike -- host [--codec h264|mjpeg] [--fps 20] [--bitrate 2M] [--scale 0.7] [--port 5003]
              Controller: dotnet run --project spike/H264Spike -- controller --host <IP Host> [--codec h264|mjpeg] [--port 5003]
              (Host và Controller phải dùng cùng --codec.)

            Mở tường lửa cổng 5003 trên Host. Ctrl+C để dừng và in TỔNG KẾT.
            """);
    }
}

/// <summary>Tham số dòng lệnh của spike.</summary>
internal sealed record SpikeOptions(
    string Mode,
    string Codec,
    int Fps,
    string Bitrate,
    double Scale,
    int Port,
    string? Host,
    string FfmpegPath,
    string FfplayPath)
{
    public static SpikeOptions Parse(string[] args)
    {
        string mode = args[0].ToLowerInvariant();
        string codec = "h264";
        int fps = 20;
        string bitrate = "2M";
        double scale = 0.7;
        int port = 5003;
        string? host = null;
        string ffmpeg = "ffmpeg";
        string ffplay = "ffplay";

        for (int i = 1; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Thiếu giá trị cho {args[i]}.");
            switch (args[i])
            {
                case "--codec": codec = Next().ToLowerInvariant(); break;
                case "--fps": fps = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--bitrate": bitrate = Next(); break;
                case "--scale": scale = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--port": port = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--host": host = Next(); break;
                case "--ffmpeg": ffmpeg = Next(); break;
                case "--ffplay": ffplay = Next(); break;
                default: throw new ArgumentException($"Tham số lạ: {args[i]}");
            }
        }

        if (codec is not ("h264" or "mjpeg"))
        {
            throw new ArgumentException("--codec chỉ nhận h264 hoặc mjpeg.");
        }

        if (fps is < 1 or > 60 || scale is <= 0 or > 1 || port is < 1 or > 65535)
        {
            throw new ArgumentException("--fps 1..60, --scale (0, 1], --port 1..65535.");
        }

        if (!System.Text.RegularExpressions.Regex.IsMatch(bitrate, @"^\d{1,5}[kKmM]?$"))
        {
            throw new ArgumentException("--bitrate dạng 2M hoặc 1500k.");
        }

        return new SpikeOptions(mode, codec, fps, bitrate, scale, port, host, ffmpeg, ffplay);
    }
}

/// <summary>Dựng lệnh FFmpeg/ffplay bằng ArgumentList (không nối chuỗi, không qua cmd.exe).</summary>
internal static class FfmpegArguments
{
    public static ProcessStartInfo CreateEncoder(SpikeOptions o)
    {
        var info = NewInfo(o.FfmpegPath, redirectStdin: false, redirectStdout: true);
        string scaleFilter = string.Create(
            CultureInfo.InvariantCulture,
            $"scale=trunc(iw*{o.Scale}/2)*2:trunc(ih*{o.Scale}/2)*2");
        string fps = o.Fps.ToString(CultureInfo.InvariantCulture);

        Add(info, "-hide_banner", "-loglevel", "error",
            "-f", "gdigrab", "-framerate", fps, "-draw_mouse", "1", "-i", "desktop",
            "-vf", scaleFilter);

        if (o.Codec == "h264")
        {
            Add(info,
                "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency",
                "-bf", "0", "-g", fps, "-b:v", o.Bitrate, "-maxrate", o.Bitrate, "-bufsize", o.Bitrate,
                "-pix_fmt", "yuv420p");
        }
        else
        {
            // MJPEG ≈ cách làm JPEG từng khung hiện tại (US08/US09) để so sánh cùng đường ống.
            Add(info, "-c:v", "mjpeg", "-q:v", "6", "-pix_fmt", "yuvj420p");
        }

        Add(info, "-f", ContainerFormat(o.Codec), "-flush_packets", "1", "pipe:1");
        return info;
    }

    public static ProcessStartInfo CreatePlayer(SpikeOptions o)
    {
        var info = NewInfo(o.FfplayPath, redirectStdin: true, redirectStdout: false);
        // Khai báo sẵn định dạng đầu vào: với -probesize 32 ffplay không tự dò được MJPEG trong luồng.
        Add(info, "-hide_banner", "-loglevel", "error",
            "-fflags", "nobuffer", "-flags", "low_delay", "-framedrop",
            "-probesize", "32", "-analyzeduration", "0", "-sync", "ext",
            "-window_title", $"US22 Spike {o.Codec.ToUpperInvariant()} - Controller",
            "-f", ContainerFormat(o.Codec), "-i", "pipe:0");
        return info;
    }

    /// <summary>
    /// H.264 đi trong MPEG-TS; MJPEG đi dạng luồng JPEG thô (<c>mjpeg</c>) vì MPEG-TS không hỗ trợ MJPEG chuẩn.
    /// Host và Controller phải dùng cùng <c>--codec</c>.
    /// </summary>
    public static string ContainerFormat(string codec) => codec == "mjpeg" ? "mjpeg" : "mpegts";

    private static ProcessStartInfo NewInfo(string fileName, bool redirectStdin, bool redirectStdout) => new()
    {
        FileName = fileName,
        UseShellExecute = false,
        RedirectStandardInput = redirectStdin,
        RedirectStandardOutput = redirectStdout,
        RedirectStandardError = true,
        CreateNoWindow = true
    };

    private static void Add(ProcessStartInfo info, params string[] arguments)
    {
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }
    }
}

internal static class SpikeMath
{
    /// <summary>%CPU của 1 tiến trình trên toàn máy (giống cột CPU của Task Manager).</summary>
    public static double CpuPercent(TimeSpan cpuDelta, TimeSpan wallDelta, int processorCount) =>
        wallDelta <= TimeSpan.Zero || processorCount <= 0
            ? 0
            : Math.Clamp(cpuDelta.TotalMilliseconds / (wallDelta.TotalMilliseconds * processorCount) * 100, 0, 100);
}
