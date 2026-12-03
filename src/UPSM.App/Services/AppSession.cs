using UPSM.Core.Analytics;
using UPSM.Core.Apk;
using UPSM.Core.Cloud;
using UPSM.Core.Data;
using UPSM.Core.Save;

namespace UPSM.App.Services;

/// <summary>
/// Application-wide session coordinator bridging UPSM.Core services and WinUI 3 views.
/// </summary>
public sealed class AppSession
{
    public UpsmDbContext Db { get; }
    public WorkspaceService Workspace { get; }
    public TapTapAuthClient TapTapAuth { get; }
    public LeanCloudClient LeanCloud { get; }
    public PhigrosApkImporter ApkImporter { get; }
    public MediaCacheService MediaCache { get; }
    public AppUpdateService Updater { get; } = new();

    public static Version CurrentAppVersion
    {
        get
        {
            var raw = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version;
            return raw is null ? new Version(2, 0, 3, 0) : AppUpdateService.NormalizeVersion(raw);
        }
    }

    public static string CurrentVersionDisplay =>
        $"v{CurrentAppVersion.Major}.{CurrentAppVersion.Minor}.{Math.Max(0, CurrentAppVersion.Build)}";

    public AccountRecord? CurrentAccount { get; private set; }
    public IReadOnlyList<RemoteGameSave> RemoteSaves { get; private set; } = Array.Empty<RemoteGameSave>();
    public RemoteGameSave? SelectedRemoteSave { get; private set; }
    public WorkspaceStatus Status { get; private set; } = new("none", null, string.Empty, false, false, null, false, 0);
    public CatalogStats Catalog { get; private set; } = new(false, "未导入 APK", 0, 0, 0, 0, 0);

    public event Action? StateChanged;
    public event Action<string, bool>? ToastRequested;
    public event Action? LoginRequested;
    public event Action<string?>? ImportWizardRequested;

    public AppSession()
    {
        Db = new UpsmDbContext();
        Db.Initialize();
        Workspace = new WorkspaceService(Db);
        TapTapAuth = new TapTapAuthClient();
        LeanCloud = new LeanCloudClient();
        ApkImporter = new PhigrosApkImporter(Db);
        MediaCache = new MediaCacheService(Workspace);
    }

    public void RefreshLocalState()
    {
        CurrentAccount = Workspace.GetActiveAccount();
        Status = Workspace.GetWorkspaceStatus();
        Catalog = Workspace.GetCatalogStats();
        StateChanged?.Invoke();
    }

    public async Task InitializeStartupAsync()
    {
        RefreshLocalState();

        if (CurrentAccount is null)
        {
            Workspace.ClearAllSaveData();
            RefreshLocalState();
        }

        // Gate 1 (First): Mandatory Phigros APK catalog import before login
        if (!Catalog.HasCatalog)
        {
            ImportWizardRequested?.Invoke(null);
            return;
        }

        // Gate 2 (Second): Mandatory TapTap login
        if (CurrentAccount is null)
        {
            LoginRequested?.Invoke();
            return;
        }

        try
        {
            RemoteSaves = await LeanCloud.ReadRemoteSavesAsync(CurrentAccount.SessionToken);
            SelectedRemoteSave = RemoteSaves.FirstOrDefault();

            if ((!Status.HasLoadedSave || Status.AccountId != CurrentAccount.ObjectId)
                && SelectedRemoteSave?.GameFileUrl is { } url)
            {
                byte[] raw = await LeanCloud.DownloadSaveBytesAsync(url);
                var pkg = new CloudSavePackage(raw);
                Workspace.LoadCloudPackageIntoWorkspace(
                    pkg,
                    $"TapTap 云端 ({CurrentAccount.Nickname})",
                    CurrentAccount.ObjectId,
                    saveSnapshot: true,
                    "cloud_pull",
                    "启动自动拉取");
                RefreshLocalState();
                ShowToast($"已自动连接云端账号 {CurrentAccount.Nickname}");
            }
            else
            {
                RefreshLocalState();
            }
        }
        catch (Exception ex)
        {
            ShowToast($"自动连接云端失败：{ex.Message}", isError: true);
            bool isAuthError = ex is System.Net.Http.HttpRequestException hre &&
                (hre.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
                 hre.StatusCode == System.Net.HttpStatusCode.Forbidden);

            if (isAuthError || !Status.HasLoadedSave || Status.AccountId != CurrentAccount.ObjectId)
            {
                Logout();
            }
        }
    }

    public async Task UpdateNicknameAsync(string newNickname)
    {
        if (CurrentAccount is null)
            throw new InvalidOperationException("请先登录 TapTap 账号");

        string trimmed = (newNickname ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new ArgumentException("昵称不能为空");

        await LeanCloud.UpdateNicknameAsync(CurrentAccount.SessionToken, CurrentAccount.ObjectId, trimmed);
        CurrentAccount = CurrentAccount with { Nickname = trimmed };
        Workspace.SaveAccount(CurrentAccount);
        RefreshLocalState();
        ShowToast("昵称已更新");
    }

    public async Task CompleteTapTapLoginAsync(TapTapLoginResult login)
    {
        RemoteSaves = await LeanCloud.ReadRemoteSavesAsync(login.SessionToken);
        SelectedRemoteSave = RemoteSaves.FirstOrDefault();

        string avatar = SelectedRemoteSave?.ParsedSummary.Avatar ?? "Introduction";
        var account = new AccountRecord(
            login.ObjectId,
            login.Username,
            login.Nickname,
            avatar,
            login.SessionToken,
            SelectedRemoteSave?.ObjectId,
            SelectedRemoteSave?.UpdatedAt);
        Workspace.SaveAccount(account);
        CurrentAccount = account;

        if (SelectedRemoteSave?.GameFileUrl is { } url)
        {
            byte[] raw = await LeanCloud.DownloadSaveBytesAsync(url);
            var pkg = new CloudSavePackage(raw);
            Workspace.LoadCloudPackageIntoWorkspace(
                pkg,
                $"TapTap 云端 ({login.Nickname})",
                login.ObjectId,
                saveSnapshot: true,
                "cloud_pull",
                "扫码登录拉取");
        }

        RefreshLocalState();
        var rks = RksAnalyzer.ComputePlayerRks(Workspace.GetCurrentRecords(), Workspace.GetDiffMap());
        ShowToast($"已载入云存档 · RKS {rks:F4}");

        if (!Catalog.HasCatalog)
            ImportWizardRequested?.Invoke(null);
    }

    public async Task RefreshFromCloudAsync()
    {
        if (CurrentAccount is null)
        {
            LoginRequested?.Invoke();
            return;
        }

        RemoteSaves = await LeanCloud.ReadRemoteSavesAsync(CurrentAccount.SessionToken);
        SelectedRemoteSave = RemoteSaves.FirstOrDefault()
            ?? throw new InvalidOperationException("云端未找到可用存档");

        if (string.IsNullOrEmpty(SelectedRemoteSave.GameFileUrl))
            throw new InvalidOperationException("云端存档缺少下载链接");

        byte[] raw = await LeanCloud.DownloadSaveBytesAsync(SelectedRemoteSave.GameFileUrl);
        var pkg = new CloudSavePackage(raw);
        Workspace.LoadCloudPackageIntoWorkspace(
            pkg,
            $"TapTap 云端 ({CurrentAccount.Nickname})",
            CurrentAccount.ObjectId,
            saveSnapshot: true,
            "cloud_pull",
            "手动从云端刷新");

        RefreshLocalState();
        ShowToast("已从云端刷新最新存档");
    }

    public async Task SyncToCloudAsync()
    {
        if (CurrentAccount is null)
        {
            LoginRequested?.Invoke();
            return;
        }

        if (SelectedRemoteSave is null)
        {
            RemoteSaves = await LeanCloud.ReadRemoteSavesAsync(CurrentAccount.SessionToken);
            SelectedRemoteSave = RemoteSaves.FirstOrDefault()
                ?? throw new InvalidOperationException("未在云端找到可覆盖的档案");
        }

        var result = await Workspace.SyncToCloudAsync(LeanCloud, CurrentAccount, SelectedRemoteSave);
        RemoteSaves = await LeanCloud.ReadRemoteSavesAsync(CurrentAccount.SessionToken);
        SelectedRemoteSave = RemoteSaves.FirstOrDefault();

        var updatedAccount = CurrentAccount with
        {
            SelectedSaveId = SelectedRemoteSave?.ObjectId ?? CurrentAccount.SelectedSaveId,
            SaveUpdatedAt = result.UpdatedAt,
            Avatar = Workspace.GetCurrentUserProfile().Avatar,
        };
        Workspace.SaveAccount(updatedAccount);

        RefreshLocalState();
        ShowToast("已同步到云端，打开游戏点击【从云端同步】即可生效");
    }

    public void Logout()
    {
        Workspace.Logout();
        CurrentAccount = null;
        RemoteSaves = Array.Empty<RemoteGameSave>();
        SelectedRemoteSave = null;
        RefreshLocalState();
        ShowToast("已退出登录，已清除本机存档数据");
        LoginRequested?.Invoke();
    }

    public void NotifyDataMutated() => RefreshLocalState();

    public int DiscardPendingChanges()
    {
        int count = Workspace.DiscardPendingChanges();
        RefreshLocalState();
        if (count > 0)
            ShowToast($"已撤销 {count} 项未同步更改");
        return count;
    }

    public void ShowToast(string message, bool isError = false) => ToastRequested?.Invoke(message, isError);
    public void OpenImportWizard(string? droppedApkPath = null) => ImportWizardRequested?.Invoke(droppedApkPath);
    public void OpenLogin() => LoginRequested?.Invoke();
}
