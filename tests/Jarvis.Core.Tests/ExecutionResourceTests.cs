using System.Reflection;
using Jarvis.Agent.Core;
using Jarvis.Agent.Core.Execution;
using Jarvis.Protocol;

namespace Jarvis.Core.Tests;

public sealed class ExecutionResourceTests
{
    [Fact]
    public async Task Reads_share_a_path_but_writes_wait_and_other_paths_remain_available()
    {
        using var coordinator = Create();
        var a = await Acquire(coordinator, "a", "fs|C:/repo/a.txt", false);
        var b = await Acquire(coordinator, "b", "fs|C:/repo/a.txt", false);
        var write = Acquire(coordinator, "c", "fs|C:/repo/a.txt", true);
        Assert.False(write.IsCompleted);
        using (await Acquire(coordinator, "d", "fs|C:/repo/b.txt", true)) { }
        a.Dispose(); Assert.False(write.IsCompleted);
        b.Dispose(); (await write.WaitAsync(TimeSpan.FromSeconds(2))).Dispose();
    }

    [Fact]
    public async Task Directory_claims_cover_children_and_waiting_writers_are_not_starved_by_new_readers()
    {
        using var coordinator = Create();
        var first = await Acquire(coordinator, "a", "fs|C:/repo", false);
        var writer = Acquire(coordinator, "b", "fs|C:/repo/file.cs", true);
        var laterRead = Acquire(coordinator, "c", "fs|C:/repo/file.cs", false);
        Assert.False(laterRead.IsCompleted);
        first.Dispose();
        var held = await writer.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(laterRead.IsCompleted);
        held.Dispose(); (await laterRead.WaitAsync(TimeSpan.FromSeconds(2))).Dispose();
    }

    [Fact]
    public async Task Cancelled_resource_waits_do_not_steal_the_resource_when_it_is_released()
    {
        using var coordinator = Create();
        var first = await Acquire(coordinator, "a", "desktop", true);
        using var stop = new CancellationTokenSource();
        var cancelled = Acquire(coordinator, "b", "desktop", true, stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await cancelled);
        first.Dispose();
        using var next = await Acquire(coordinator, "c", "desktop", true).WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Cancelled_browser_call_releases_desktop_lease_even_if_old_session_never_disposes_it()
    {
        using var coordinator = Create();
        using var oldSessionStop = new CancellationTokenSource();
        var oldRaw = (IExecutionResourceLease)await Acquire(
            coordinator, "old-session", ["browser|old-session", "desktop"], true, CancellationToken.None);
        var oldSession = CancellationBoundResourceLease.Bind(oldRaw, oldSessionStop.Token);
        var newSession = Acquire(
            coordinator, "new-session", ["browser|new-session", "desktop"], true, CancellationToken.None);

        Assert.False(newSession.IsCompleted);

        oldSessionStop.Cancel();
        using var acquired = await newSession.WaitAsync(TimeSpan.FromSeconds(2));
        oldSession.Dispose();
    }

    [Fact]
    public async Task Cancelled_computer_permission_call_releases_desktop_lease_while_prompt_unwinds()
    {
        using var coordinator = Create();
        using var permissionStop = new CancellationTokenSource();
        var requestAccess = new ToolDescriptor("computer.request_access", "computer__request_access", "computer", "",
            WireJson.Element(new { type = "object" }), ReadOnly: true, Sensitive: true);
        Assert.True(ToolExecutionResources.ReleaseCallLeaseOnCancellation(requestAccess));

        var rawPermission = (IExecutionResourceLease)await Acquire(
            coordinator, "old-session", "desktop", true, CancellationToken.None);
        var permission = CancellationBoundResourceLease.Bind(rawPermission, permissionStop.Token);
        var browser = Acquire(
            coordinator, "new-session", ["browser|new-session", "desktop"], true, CancellationToken.None);

        Assert.False(browser.IsCompleted);

        permissionStop.Cancel();
        using var acquired = await browser.WaitAsync(TimeSpan.FromSeconds(2));
        permission.Dispose();
    }

    [Fact]
    public async Task A_background_job_can_retain_resources_after_its_start_call_returns()
    {
        using var coordinator = Create();
        var call = await Acquire(coordinator, "a", "fs|C:/output", true);
        var retain = call.GetType().GetMethod("Retain", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(retain);
        var job = (IDisposable)retain.Invoke(call, null)!;
        call.Dispose();
        var other = Acquire(coordinator, "b", "fs|C:/output/a.dll", true);
        Assert.False(other.IsCompleted);
        job.Dispose(); (await other.WaitAsync(TimeSpan.FromSeconds(2))).Dispose();
    }

    [Fact]
    public async Task Unknown_shell_effects_exclude_files_and_desktop_but_not_owned_job_control()
    {
        using var coordinator = Create();
        var command = await Acquire(coordinator, "a", "*", true);
        var read = Acquire(coordinator, "b", "fs|C:/repo", false);
        var desktop = Acquire(coordinator, "c", "desktop", true);
        Assert.False(read.IsCompleted); Assert.False(desktop.IsCompleted);
        using (await Acquire(coordinator, "a", "job|owned-id", true).WaitAsync(TimeSpan.FromSeconds(2))) { }
        command.Dispose();
        (await read.WaitAsync(TimeSpan.FromSeconds(2))).Dispose();
        (await desktop.WaitAsync(TimeSpan.FromSeconds(2))).Dispose();
    }

    [Fact]
    public async Task Retained_background_shell_does_not_block_its_own_session_reads_but_still_blocks_writes_and_other_sessions()
    {
        using var coordinator = Create();
        var initialCall = (IExecutionResourceLease)await Acquire(coordinator, "session-a", "*", true);
        var backgroundJob = initialCall.Retain();
        var ownRead = Acquire(coordinator, "session-a", "fs|C:/repo/readme.md", false);
        Assert.False(ownRead.IsCompleted); // A foreground shell still excludes reads.

        initialCall.Dispose(); // exec_command returned a session_id while its owned process lives.
        using var readLease = await ownRead.WaitAsync(TimeSpan.FromSeconds(2));
        var otherRead = Acquire(coordinator, "session-b", "fs|C:/repo/other.md", false);
        var ownWrite = Acquire(coordinator, "session-a", "fs|C:/repo/build.dll", true);
        Assert.False(otherRead.IsCompleted);
        Assert.False(ownWrite.IsCompleted);

        backgroundJob.Dispose();
        (await otherRead.WaitAsync(TimeSpan.FromSeconds(2))).Dispose();
        (await ownWrite.WaitAsync(TimeSpan.FromSeconds(2))).Dispose();
    }

    [Fact]
    public async Task Parallel_shells_share_only_with_another_opted_in_application_session()
    {
        var shell = new ToolDescriptor("unified_exec.exec_command", "exec_command", "shell", "", WireJson.Element(new { type = "object" }), false);
        var args = WireJson.Element(new { });
        var a = new AgentExecutionContext(Path.GetTempPath(), "A", AgentSessionRules.NewSessionId()) { OwnerId = "owner", AgentDeviceId = "device" };
        var b = a with { SessionId = AgentSessionRules.NewSessionId(), CallId = "B" };
        ToolResourceClaims Claims(AgentExecutionContext ctx, bool optIn) => ToolExecutionResources.For(shell, args, ctx, optIn);
        var aClaims = Claims(a, true);
        var bClaims = Claims(b, true);
        using var coordinator = new ExecutionResourceCoordinator();
        var first = (IExecutionResourceLease)await coordinator.AcquireAsync("A", aClaims.Resources, aClaims.Exclusive, default);
        using var job = first.Retain();
        first.Dispose();
        using var second = await coordinator.AcquireAsync("B", bClaims.Resources, bClaims.Exclusive, default).WaitAsync(TimeSpan.FromSeconds(2));

        // Already running jobs keep their original policy until exit, even after a settings change.
        using var stop = new CancellationTokenSource();
        var blocked = new[]
        {
            coordinator.AcquireAsync("A", aClaims.Resources, true, stop.Token),
            coordinator.AcquireAsync("C", Claims(b, false).Resources, true, stop.Token),
            coordinator.AcquireAsync("C", Claims(b with { SessionId = AgentSessionRules.NewEphemeralExecutionId() }, true).Resources, true, stop.Token),
            coordinator.AcquireAsync("A", ["fs|/shared/file"], true, stop.Token),
            coordinator.AcquireAsync("B", ["desktop"], true, stop.Token)
        };
        Assert.All(blocked, t => Assert.False(t.IsCompleted));
        stop.Cancel();
        foreach (var task in blocked) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task Structured_git_queries_share_the_repository_but_writes_still_wait()
    {
        var git = new ToolDescriptor("git.git_log", "git__git_log", "git", "", WireJson.Element(new { type = "object" }), true, true);
        var context = new AgentExecutionContext(Path.GetTempPath(), "A", "s");
        var query = ToolExecutionResources.For(git, WireJson.Element(new { }), context);
        using var coordinator = new ExecutionResourceCoordinator();
        using var first = await coordinator.AcquireAsync("A", query.Resources, query.Exclusive, default);
        using var other = await coordinator.AcquireAsync("B", query.Resources, query.Exclusive, default).WaitAsync(TimeSpan.FromSeconds(2));
        using var stop = new CancellationTokenSource();
        var write = coordinator.AcquireAsync("B", ["fs|" + Path.Combine(context.Workspace, "example.txt")], true, stop.Token);
        Assert.False(write.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write);
    }

    [Fact]
    public async Task Pending_same_session_write_behind_background_shell_does_not_starve_a_later_read()
    {
        using var coordinator = Create();
        var startingCall = (IExecutionResourceLease)await Acquire(coordinator, "owner", "*", true);
        var background = startingCall.Retain();
        startingCall.Dispose();

        var waitingWrite = Acquire(coordinator, "owner", "fs|C:/repo/file.cs", true);
        Assert.False(waitingWrite.IsCompleted);
        using (await Acquire(coordinator, "owner", "fs|C:/repo/file.cs", false).WaitAsync(TimeSpan.FromSeconds(2))) { }
        Assert.False(waitingWrite.IsCompleted);
        background.Dispose();
        (await waitingWrite.WaitAsync(TimeSpan.FromSeconds(2))).Dispose();
    }

    private static IDisposable Create()
    {
        var type = typeof(AgentConnection).Assembly.GetType("Jarvis.Agent.Core.Execution.ExecutionResourceCoordinator");
        Assert.NotNull(type);
        return (IDisposable)Activator.CreateInstance(type, 100)!;
    }
    private static Task<IDisposable> Acquire(object coordinator, string owner, string resource, bool exclusive, CancellationToken ct = default) =>
        Acquire(coordinator, owner, [resource], exclusive, ct);

    private static Task<IDisposable> Acquire(object coordinator, string owner, string[] resources, bool exclusive,
        CancellationToken cancellationToken) =>
        (Task<IDisposable>)coordinator.GetType().GetMethod("AcquireAsync")!.Invoke(
            coordinator, [owner, resources, exclusive, cancellationToken])!;
}
