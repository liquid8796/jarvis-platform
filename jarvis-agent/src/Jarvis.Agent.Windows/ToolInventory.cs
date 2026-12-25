using System.IO;
using Jarvis.Agent.Core.ImageGeneration;
using Jarvis.Agent.Windows.ImageGeneration;
using System.Windows;
using Jarvis.Agent.Core;
using Jarvis.Agent.Core.Execution;
using Jarvis.Protocol;
using JarvisCode.App.Services;
using JarvisCode.Core.Tools;
using JarvisCode.Core.Tools.BuiltIn;
namespace Jarvis.Agent.Windows;
public sealed class ToolInventory : IDisposable
{
    private readonly IBrowserRuntimeClient _browser;
    public IBrowserRuntimeClient BrowserRuntime => _browser;
    private readonly ImageGenerationToolSet _imageGen;
    private readonly UnityMcpToolSet _unity;
    private readonly BlenderMcpToolSet _blender;
    private readonly ReaMcpToolSet _rea;
    private readonly BabylonEditorMcpToolSet _babylonEditor;
    private readonly SessionFileObservations _fileObservations = new();
    private readonly SessionBrowserToolSet _browserTools;
    private readonly NativeInspectionToolSet _nativeInspection;
    public event Action<string>? BrowserSessionStopRequested;
    private readonly TeachController? _teach;
    private readonly ComputerStateTracker _computerStates = new();
    private readonly CodexComputerUseTool _computerUse;
    /// <summary>The user pressed Esc twice while computer_use was driving the desktop.</summary>
    public event Action<string>? ComputerUseEmergencyStop;
    public IReadOnlyList<IAgentTool> Tools { get; }
    public ToolInventory(IUserQuestions questions, IArtifactSink artifacts, Func<Window?>? mainWindow = null, string? settingsRoot = null,
        IBrowserRuntimeClient? browserRuntime = null)
    {
        var root = settingsRoot ?? AgentProfile.Root;
        _nativeInspection = new NativeInspectionToolSet(root);
        var settings = new UiSettingsStore(Path.Combine(root, "computer-settings.json"));
        settings.Current.ComputerUseFullPermissionProvider = () => ToolConsentScope.IsFullPermission;
        settings.Current.ComputerUseEnabled = true;
        settings.Current.ComputerUseRequireGrants = true;
        // Do not let computer-use request permission to operate this agent's own approval/settings windows.
        foreach (var name in new[] { "Jarvis Agent", "Jarvis.Agent.Desktop", "jarvis-agent" })
            if (!settings.Current.ComputerUseDeniedApps.Contains(name)) settings.Current.ComputerUseDeniedApps.Add(name);
        _browser = browserRuntime ?? new BrowserRuntimeClient();
        _browser.ApplicationStopRequested += id => BrowserSessionStopRequested?.Invoke(id);
        if (mainWindow is not null) _teach = new TeachController(mainWindow, () => settings.Current);
        var tools = new List<IAgentTool>();
        void Add(string category, IEnumerable<ITool> source) => tools.AddRange(source.Select(t => new LegacyToolAdapter(t, category, questions, artifacts, root, category == "filesystem" ? _fileObservations : null)));

        var vendorComputerTools = ComputerUseTools.Create(settings, _teach);
        IAgentTool InternalComputer(string name) => new LegacyToolAdapter(
            vendorComputerTools.Single(tool => tool.Name == name), "computer", questions, artifacts, root);
        _computerUse = new CodexComputerUseTool(settings, InternalComputer("request_access"), InternalComputer("open_application"));
        _computerUse.EmergencyStopRequested += reason => ComputerUseEmergencyStop?.Invoke(reason);
        tools.Add(_computerUse);
        _browserTools = new SessionBrowserToolSet(_browser, _computerStates);
        tools.AddRange(_browserTools.Tools);
        _imageGen = new ImageGenerationToolSet(Path.Combine(root, "imagegen"),
            new ChatGptExtensionImageBackend(_browser, new ImageGenBrowserBindingStore(root)), new ImageArtifactStore());
        tools.AddRange(_imageGen.Tools);
        tools.AddRange(_nativeInspection.Tools);
        Add("visualize", VisualizeTools.Create());
        Add("filesystem", [new ReadFileTool(), new ReadDocumentTool(), new ListDirectoryTool(), new GlobTool(), new GrepTool()]);
        tools.Add(new CodexApplyPatchTool(_fileObservations, root));
        tools.Add(new CodexViewImageTool(root));
        Add("git", [new GitStatusTool(), new GitDiffTool(), new GitLogTool(), new GitShowTool(), new GitBlameTool()]);
        Add("workflow", [new TodoTool(), new AskUserQuestionTool()]);
        _unity = new UnityMcpToolSet(Path.Combine(root, UnityMcpConfig.FileName));
        tools.AddRange(_unity.Tools);
        _blender = new BlenderMcpToolSet(Path.Combine(root, BlenderMcpConfig.FileName));
        tools.AddRange(_blender.Tools);
        _rea = new ReaMcpToolSet(Path.Combine(root, ReaMcpConfig.FileName));
        tools.AddRange(_rea.Tools);
        _babylonEditor = new BabylonEditorMcpToolSet(Path.Combine(root, BabylonEditorMcpConfig.FileName));
        tools.AddRange(_babylonEditor.Tools);
        Tools = tools;
    }
    public async Task StopSessionAsync(AgentSessionIdentity identity, bool close, CancellationToken ct)
    {
        _imageGen.Jobs.StopSession(identity);
        _unity.StopSession(identity.SessionId);
        _blender.StopSession(identity.SessionId);
        _rea.StopSession(identity.SessionId);
        _babylonEditor.StopSession(identity.SessionId);
        _computerStates.Invalidate(identity.SessionId);
        _computerUse.ClearAnnotations(identity.SessionId);
        if (close) _fileObservations.Forget(identity);
        try { await _browserTools.StopSessionAsync(identity, close, ct); }
        finally { if (close) _computerStates.InvalidateAll(); }
    }
    public void Pause() { _imageGen.Jobs.Pause(); _unity.Pause(); _blender.Pause(); _rea.Pause(); _babylonEditor.Pause(); _computerStates.InvalidateAll(); _computerUse.ClearAnnotations(null); _teach?.End(); }
    public void Dispose() { Pause(); _imageGen.Dispose(); _unity.Dispose(); _blender.Dispose(); _rea.Dispose(); _babylonEditor.Dispose(); _computerUse.Dispose(); _browser.Dispose(); }
}
