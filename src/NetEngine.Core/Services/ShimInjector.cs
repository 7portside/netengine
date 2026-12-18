using System.Diagnostics;
using System.Text;

namespace NetEngine.Core.Services;

/// <summary>Locates the native runtime (injector + shim for x64 and x86) and invokes the injector.</summary>
public class ShimInjector
{
    public sealed record InjectionResult(bool Success, int ExitCode, string Error, bool AccessDenied)
    {
        public static InjectionResult Ok() => new(true, 0, string.Empty, false);
        public static InjectionResult Fail(int exitCode, string error, bool accessDenied = false) => new(false, exitCode, error, accessDenied);
    }

    public string NativeRoot { get; }
    private readonly LogService _log;

    public ShimInjector(LogService log, string? nativeRoot = null)
    {
        _log = log;
        NativeRoot = ResolveNativeRoot(nativeRoot);
    }

    public virtual bool IsAvailable => File.Exists(Path.Combine(NativeRoot, "x64", "ne-inject.exe")) &&
                                       File.Exists(Path.Combine(NativeRoot, "x64", "shim.dll"));

    public string GetInjectorPath(string architecture) => Path.Combine(NativeRoot, architecture, "ne-inject.exe");
    public string GetShimPath(string architecture) => Path.Combine(NativeRoot, architecture, "shim.dll");

    private static string ResolveNativeRoot(string? explicitRoot)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot))
        {
            return Path.GetFullPath(explicitRoot);
        }

        var baseDir = AppContext.BaseDirectory;
        var direct = Path.Combine(baseDir, "native");
        if (File.Exists(Path.Combine(direct, "x64", "ne-inject.exe")))
        {
            return direct;
        }

        // Development layout: walk up to the repository root and use artifacts/native.
        var dir = new DirectoryInfo(baseDir);
        for (var i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "artifacts", "native");
            if (File.Exists(Path.Combine(candidate, "x64", "ne-inject.exe")))
            {
                return candidate;
            }
        }

        var cwdCandidate = Path.Combine(Environment.CurrentDirectory, "artifacts", "native");
        if (File.Exists(Path.Combine(cwdCandidate, "x64", "ne-inject.exe")))
        {
            return cwdCandidate;
        }

        return direct;
    }

    /// <summary>Reads the PE machine field: returns "x86" or "x64". ARM64 and unknown formats are not supported.</summary>
    public static string DetectArchitecture(string executablePath)
    {
        using var stream = new FileStream(executablePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (stream.Length < 0x40)
        {
            throw new InvalidDataException("Файл слишком мал для PE-заголовка.");
        }

        stream.Position = 0x3C;
        var peOffset = reader.ReadInt32();
        if (peOffset < 0 || peOffset + 6 > stream.Length)
        {
            throw new InvalidDataException("Некорректный PE-заголовок.");
        }

        stream.Position = peOffset;
        var signature = reader.ReadUInt32();
        if (signature != 0x00004550)
        {
            throw new InvalidDataException("Файл не является PE-образом Windows.");
        }

        var machine = reader.ReadUInt16();
        return machine switch
        {
            0x014C => "x86",
            0x8664 => "x64",
            0xAA64 => throw new PlatformNotSupportedException("ARM64-процессы пока не поддерживаются. Запустите 32/64-битное приложение."),
            _ => throw new PlatformNotSupportedException($"Неизвестная архитектура PE: 0x{machine:X4}."),
        };
    }

    public virtual InjectionResult Inject(int pid, string targetExecutablePath, string mappingName, bool debugShim = false)
    {
        string architecture;
        try
        {
            architecture = DetectArchitecture(targetExecutablePath);
        }
        catch (Exception ex)
        {
            return InjectionResult.Fail(20, $"Не удалось определить архитектуру процесса: {ex.Message}");
        }

        var injector = GetInjectorPath(architecture);
        var shim = GetShimPath(architecture);
        if (!File.Exists(injector) || !File.Exists(shim))
        {
            return InjectionResult.Fail(21, $"Нативные компоненты для {architecture} не найдены в «{NativeRoot}». Соберите проект: scripts\\build.ps1 (или npm run build).");
        }

        var psi = new ProcessStartInfo
        {
            FileName = injector,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(injector)!,
        };
        psi.ArgumentList.Add("--pid");
        psi.ArgumentList.Add(pid.ToString());
        psi.ArgumentList.Add("--dll");
        psi.ArgumentList.Add(Path.GetFullPath(shim));
        psi.ArgumentList.Add("--map");
        psi.ArgumentList.Add(mappingName);
        if (debugShim)
        {
            psi.ArgumentList.Add("--debug");
        }

        try
        {
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Не удалось запустить ne-inject.exe.");
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(20_000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Ignore.
                }

                return InjectionResult.Fail(22, "Инжектор не ответил за 20 секунд.");
            }

            var stdout = stdoutTask.GetAwaiter().GetResult().Trim();
            var stderr = stderrTask.GetAwaiter().GetResult().Trim();
            var code = process.ExitCode;
            if (code == 0)
            {
                return InjectionResult.Ok();
            }

            var message = !string.IsNullOrWhiteSpace(stderr) ? stderr : !string.IsNullOrWhiteSpace(stdout) ? stdout : $"Код ошибки инжектора {code}.";
            message = message.Replace("\r", " ").Replace("\n", " ").Trim();
            var accessDenied = code == 10 || message.Contains("ACCESS_DENIED", StringComparison.OrdinalIgnoreCase);
            _log.Debug("injector", $"PID {pid} ({architecture}) → код {code}: {message}");
            return InjectionResult.Fail(code, HumanizeError(code, message), accessDenied);
        }
        catch (Exception ex)
        {
            return InjectionResult.Fail(23, $"Ошибка запуска инжектора: {ex.Message}");
        }
    }

    private static string HumanizeError(int code, string raw)
    {
        var prefix = code switch
        {
            10 => "Отказано в доступе. Если приложение запущено от администратора, перезапустите NetEngine от имени администратора.",
            11 => "Процесс уже завершён.",
            12 => "Не удалось выделить память в целевом процессе.",
            13 => "Не удалось загрузить shim.dll в процесс (возможно, блокирует антивирус или защита процесса).",
            14 => "shim.dll загружен, но не инициализировался.",
            15 => "Инжектор не дождался инициализации shim.",
            16 => "Разрядность инжектора не совпадает с разрядностью процесса (ARM64 пока не поддерживается).",
            _ => "Ошибка внедрения.",
        };
        return $"{prefix} [{raw}]";
    }
}
