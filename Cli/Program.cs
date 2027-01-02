using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services;

namespace GalExcleTools.Cli;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOutputOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static async Task<int> Main(string[] args)
    {
        TrySetUtf8Output();
        var jsonRequested = args.Any(argument => argument == "--json");
        var logSink = new CliLogSink();
        ToolboxLog.SetSink(logSink);
        CliInvocation? invocation = null;
        try
        {
            invocation = CliArguments.Parse(args);
            if (invocation.VersionRequested)
            {
                WriteVersion(invocation, logSink);
                return 0;
            }

            if (invocation.Help)
            {
                WriteHelp(invocation.Command);
                return 0;
            }

            if (invocation.Command.Count == 0)
            {
                WriteHelp([]);
                return 0;
            }

            if (invocation.Command.Count > 0 &&
                string.Equals(invocation.Command[0], "schema", StringComparison.Ordinal))
            {
                // schema 是给机器读的清单，即使没写 --json 也输出 JSON。
                invocation = invocation.WithJson(true);
                jsonRequested = true;
            }

            using var cancellation = new CancellationTokenSource();
            ConsoleCancelEventHandler? cancelHandler = null;
            cancelHandler = (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };
            Console.CancelKeyPress += cancelHandler;
            try
            {
                var result = await ExecuteAsync(invocation, cancellation.Token);
                WriteResult(invocation, result, logSink);
                return result.ExitCode;
            }
            finally
            {
                Console.CancelKeyPress -= cancelHandler;
            }
        }
        catch (CliUsageException error)
        {
            WriteError(invocation, jsonRequested, "usage", error.Message, 2, logSink);
            return 2;
        }
        catch (CliException error)
        {
            WriteError(invocation, jsonRequested, error.Code, error.Message, 2, logSink);
            return 2;
        }
        catch (OperationCanceledException)
        {
            WriteError(invocation, jsonRequested, "cancelled", "已取消。", 130, logSink);
            return 130;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            WriteError(invocation, jsonRequested, "io_error", error.Message, 2, logSink);
            return 2;
        }
        catch (Exception error)
        {
            WriteError(invocation, jsonRequested, "unexpected_error", $"{error.GetType().Name}：{error.Message}", 2, logSink);
            return 2;
        }
        finally
        {
            ToolboxLog.SetSink(null);
        }
    }

    private static async Task<CliResult> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
    {
        if (invocation.Command.Count == 0)
        {
            throw new CliUsageException("缺少命令。用 `galex --help` 查看可用命令。");
        }

        if (invocation.Command[0] == "voice")
        {
            return await VoiceCommands.ExecuteAsync(invocation, cancellationToken).ConfigureAwait(false);
        }

        if (invocation.Command[0] == "project")
        {
            return ProjectCommands.Execute(invocation);
        }

        if (invocation.Command[0] == "source")
        {
            return await SourceCommands.ExecuteAsync(invocation, cancellationToken).ConfigureAwait(false);
        }

        if (invocation.Command[0] == "skill")
        {
            return CliSkillCommands.Execute(invocation);
        }

        if (invocation.Command[0] == "schema")
        {
            if (invocation.Command.Count != 1)
            {
                throw new CliUsageException("`galex schema` 不接受额外子命令。");
            }

            return CliSchemaCommands.Execute(invocation);
        }

        throw new CliUsageException($"不认识的命令：{invocation.Command[0]}。用 `galex --help` 查看可用命令。");
    }

    private static void WriteHelp(IReadOnlyList<string> command)
    {
        var text = CliHelp.Get(string.Join(" ", command));
        Console.Out.Write(text);
        if (!text.EndsWith('\n'))
        {
            Console.Out.WriteLine();
        }
    }

    private static void WriteVersion(CliInvocation invocation, CliLogSink logSink)
    {
        if (invocation.Json)
        {
            var payload = BuildPayload(
                "version",
                0,
                new Dictionary<string, object?>(),
                logSink.Snapshot(),
                errorCode: null,
                errorMessage: null);
            Console.Out.WriteLine(JsonSerializer.Serialize(payload, JsonOutputOptions));
            return;
        }

        Console.Out.WriteLine($"galex {CliVersion.Current}");
    }

    private static void WriteResult(CliInvocation invocation, CliResult result, CliLogSink logSink)
    {
        if (invocation.Json)
        {
            var payload = BuildPayload(
                invocation.CommandName,
                result.ExitCode,
                result.Data,
                logSink.Snapshot(),
                errorCode: null,
                errorMessage: null);
            Console.Out.WriteLine(JsonSerializer.Serialize(payload, JsonOutputOptions));
            return;
        }

        var text = result.Text;
        if (!text.EndsWith('\n'))
        {
            text += '\n';
        }

        Console.Out.Write(text);
        WriteTextWarnings(logSink);
    }

    private static void WriteError(
        CliInvocation? invocation,
        bool jsonRequested,
        string code,
        string message,
        int exitCode,
        CliLogSink logSink)
    {
        if (jsonRequested)
        {
            var payload = BuildPayload(
                invocation?.CommandName ?? "unknown",
                exitCode,
                new Dictionary<string, object?>(),
                logSink.Snapshot(),
                code,
                message);
            Console.Out.WriteLine(JsonSerializer.Serialize(payload, JsonOutputOptions));
            return;
        }

        Console.Error.WriteLine($"错误[{code}]：{message}");
        if (code == "usage")
        {
            Console.Error.WriteLine("用 `galex --help` 或 `galex <命令> --help` 查看用法。");
        }

        WriteTextWarnings(logSink);
    }

    private static Dictionary<string, object?> BuildPayload(
        string command,
        int exitCode,
        Dictionary<string, object?> data,
        IReadOnlyList<CliLogEntry> logs,
        string? errorCode,
        string? errorMessage)
    {
        var payload = new Dictionary<string, object?>
        {
            ["schemaVersion"] = 1,
            ["tool"] = "galex",
            ["version"] = CliVersion.Current,
            ["command"] = command,
            ["ok"] = exitCode == 0,
            ["exitCode"] = exitCode
        };
        foreach (var (key, value) in data)
        {
            payload[key] = value;
        }

        payload["logs"] = logs;
        if (errorCode is not null)
        {
            payload["error"] = new Dictionary<string, object?>
            {
                ["code"] = errorCode,
                ["message"] = errorMessage ?? string.Empty
            };
        }

        return payload;
    }

    private static void WriteTextWarnings(CliLogSink logSink)
    {
        foreach (var entry in logSink.Snapshot())
        {
            if (entry.Level is not ("warning" or "error"))
            {
                continue;
            }

            var exception = string.IsNullOrWhiteSpace(entry.Exception) ? string.Empty : $"（{entry.Exception}）";
            Console.Error.WriteLine($"[{entry.Level}] {entry.Message}{exception}");
        }
    }

    private static void TrySetUtf8Output()
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch (Exception error) when (error is IOException or PlatformNotSupportedException)
        {
            // 某些重定向环境不允许改控制台编码；让输出按现有编码走即可。
        }
    }
}
