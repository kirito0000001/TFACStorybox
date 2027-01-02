using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GalExcleTools.Cli;

internal static class SourceCommands
{
    public static async Task<CliResult> ExecuteAsync(
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        if (invocation.Command.Count == 0 || invocation.Command[0] != "source")
        {
            throw new CliUsageException("不认识的命令。用 `galex --help` 查看可用命令。");
        }

        var subcommand = string.Join(" ", invocation.Command.Skip(1));
        if (subcommand.Length == 0)
        {
            throw new CliUsageException("缺少源文件子命令。用 `galex source --help` 查看可用命令。");
        }

        switch (subcommand)
        {
            case "info":
                return SourceReadCommands.Info(invocation);
            case "list":
                return SourceReadCommands.List(invocation);
            case "duplicate list":
                return await SourceReadCommands.DuplicateListAsync(invocation, cancellationToken).ConfigureAwait(false);
            case "duplicate clean":
                return await SourceWriteCommands.DuplicateCleanAsync(invocation, cancellationToken).ConfigureAwait(false);
            case "import":
                return await SourceWriteCommands.ImportAsync(invocation, cancellationToken).ConfigureAwait(false);
            case "mkdir":
                return SourceWriteCommands.MakeDirectory(invocation);
            case "rename":
                return SourceWriteCommands.Rename(invocation);
            case "move":
                return SourceWriteCommands.Move(invocation);
            case "delete":
                return SourceWriteCommands.Delete(invocation);
            case "archive list":
                return SourceArchiveCommands.List(invocation);
            case "archive extract":
                return await SourceArchiveCommands.ExtractAsync(invocation, cancellationToken).ConfigureAwait(false);
            case "archive inspect":
                return SourceArchiveCommands.Inspect(invocation);
            case "name check":
                return SourceNameCommands.Check(invocation);
            case "name fix":
                return SourceNameCommands.Fix(invocation);
            case "tree":
                return SourceTreeCommands.Execute(invocation);
            case "empty clean":
                return SourceCleanupCommands.EmptyClean(invocation);
            case "junk clean":
                return SourceCleanupCommands.JunkClean(invocation);
            case "tidy":
                return await SourceTidyCommands.TidyAsync(invocation, cancellationToken).ConfigureAwait(false);
            default:
                throw new CliUsageException($"不认识的源文件命令：{subcommand}。用 `galex source --help` 查看可用命令。");
        }
    }
}
