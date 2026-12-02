using System.Text.Json;
using Jarvis.Protocol;

namespace Jarvis.Agent.Core.Execution;

public sealed record ToolResourceClaims(IReadOnlyList<string> Resources, bool Exclusive);

public static class ToolExecutionResources
{
    internal const string SessionShellPrefix = "session-shell|";

    public static ToolResourceClaims For(ToolDescriptor tool, JsonElement arguments, AgentExecutionContext context,
        bool allowParallelSessionShells = false)
    {
        var id = tool.Id.ToLowerInvariant();
        if (AgentSessionRules.IsControlTool(tool.Id)) return new([], false);
        if (id == "unified_exec.write_stdin")
            return new(["job|" + Number(arguments, "session_id")], true);
        if (id == "unified_exec.exec_command")
        {
            var claim = allowParallelSessionShells && context.TrySessionIdentity() is { } session
                ? SessionShellPrefix + session.SessionId : "*";
            return new([claim], true); // An unrestricted shell may operate outside its working directory.
        }
        if (id == "source.apply_patch") return CodexApplyPatchTool.ResourceClaims(arguments, context.Workspace);
        if (id == "process.launch")
            return new(["process-launch|" + context.IsolationScopeId], true);
        if (id is "process.get" or "process.stop")
            return new(["process-launch|" + context.IsolationScopeId + "|" + Text(arguments, "launch_id")], true);
        if (tool.Category is "session" or "workspace" or "thread" or "workflow" or "artifact" or "automation" or "async_input")
            return new(["coordination|" + tool.Category + "|" + context.IsolationScopeId], !tool.ReadOnly);
        if (tool.Category == "image_gen")
        {
            var recovery = arguments.TryGetProperty("resume", out var resume) && resume.ValueKind == JsonValueKind.True;
            return id == "image_gen.imagegen" || (id == "image_gen.read" && recovery)
                ? new(["imagegen|" + context.IsolationScopeId, "browser|" + context.IsolationScopeId], true)
                : new([], false); // Read/cancel remain available while an owned generation retains its browser lease.
        }
        if (tool.Category == "computer") return new(["desktop"], true);
        if (tool.Category == "browser")
        {
            var resources = new List<string> { "browser|" + context.IsolationScopeId };
            if (MayChangeDesktop(tool.Id)) resources.Add("desktop");
            return new(resources, true);
        }
        if (tool.Category == "visualize") return new(["desktop"], true);
        if (tool.Category is "filesystem" or "git")
        {
            var explicitDirectory = Text(arguments, "workingDirectory");
            var cwd = string.IsNullOrWhiteSpace(explicitDirectory) ? context.Workspace
                : WorkspaceDirectories.ResolvePath(explicitDirectory, context.Workspace);
            if (tool.Category == "git")
            {
                var query = tool.ReadOnly && id is "git.git_status" or "git.git_diff" or "git.git_log" or "git.git_show" or "git.git_blame";
                return new(GitClaims(WorkspaceDirectories.ResolvePath(null, cwd)), !query);
            }
            var raw = Text(arguments, "file_path") ?? Text(arguments, "notebook_path") ?? Text(arguments, "path") ??
                Text(arguments, "filePath") ?? Text(arguments, "directory");
            var path = WorkspaceDirectories.ResolvePath(raw, cwd);
            return new(["fs|" + CanonicalPath(path)], !tool.ReadOnly || tool.Sensitive);
        }
        return new(["*"], !tool.ReadOnly || tool.Sensitive);
    }

    public static bool MayChangeDesktop(string toolId) => toolId is
        "browser.navigate" or "browser.resize_window" or "browser.tabs_create_mcp" or "browser.tabs_context_mcp" or
        "browser.tabs_close_mcp" or "browser.computer" or "browser.javascript_tool" or "browser.browser_batch" or
        "browser.form_input" or "browser.file_upload" or "browser.upload_image";

    /// <summary>
    /// Interactive browser/computer calls can outlive their remote deadline while UI/driver cancellation unwinds.
    /// Their call-owned lease must therefore stop blocking shared desktop admission as soon as the call is cancelled.
    /// </summary>
    public static bool ReleaseCallLeaseOnCancellation(ToolDescriptor tool) =>
        tool.Category is "browser" or "computer";

    public static string CanonicalPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full)!;
        var current = root;
        foreach (var part in full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.LinkTarget is not null)
                current = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName
                    ?? throw new IOException("Cannot resolve a resource link safely.");
        }
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(current));
    }

    private static IReadOnlyList<string> GitClaims(string directory)
    {
        var folder = new DirectoryInfo(directory);
        while (folder is not null)
        {
            var metadata = Path.Combine(folder.FullName, ".git");
            if (Directory.Exists(metadata)) return ["fs|" + CanonicalPath(folder.FullName), "fs|" + CanonicalPath(metadata)];
            if (File.Exists(metadata))
            {
                if (new FileInfo(metadata).Length > 4096) throw new IOException("Git worktree metadata is oversized.");
                var line = File.ReadAllText(metadata).Trim();
                if (!line.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase)) throw new IOException("Invalid Git worktree metadata.");
                var gitDirectory = Path.GetFullPath(line[7..].Trim(), folder.FullName);
                var commonPath = Path.Combine(gitDirectory, "commondir");
                var claims = new List<string> { "fs|" + CanonicalPath(folder.FullName), "fs|" + CanonicalPath(gitDirectory) };
                if (File.Exists(commonPath))
                {
                    if (new FileInfo(commonPath).Length > 4096) throw new IOException("Git common-directory metadata is oversized.");
                    claims.Add("fs|" + CanonicalPath(Path.GetFullPath(File.ReadAllText(commonPath).Trim(), gitDirectory)));
                }
                return claims;
            }
            folder = folder.Parent;
        }
        return ["fs|" + CanonicalPath(directory)];
    }
    private static string? Text(JsonElement arguments, string name) => arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        ? value.GetString() : null;
    private static string Number(JsonElement arguments, string name) => arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
        ? value.GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture) : "missing";
}
