using System.Runtime.InteropServices;

namespace Virgil.ElevatedHelper;

// All WUA dynamic/COM access is confined to this adapter. WUA calls are synchronous:
// cancellation is observed by the runner between calls, never by aborting COM.
internal sealed class ComWindowsUpdateAgent : IWindowsUpdateAgent
{
    private static dynamic Create(string progId) => Activator.CreateInstance(Type.GetTypeFromProgID(progId, true)!)!;
    private dynamic? _session;
    private dynamic Session => _session ??= Create("Microsoft.Update.Session");
    public bool IsServiceRegistered(string serviceId)
    {
        dynamic manager = Create("Microsoft.Update.ServiceManager");
        for (var i = 0; i < manager.Services.Count; i++)
            if (string.Equals((string)manager.Services.Item(i).ServiceID, serviceId, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
    public void AddService(string serviceId, int flags)
    {
        dynamic manager = Create("Microsoft.Update.ServiceManager");
        manager.ClientApplicationID = "MAJ-TOTALE";
        manager.AddService2(serviceId, flags, "");
    }
    public Task<IReadOnlyList<IWindowsUpdateItem>> SearchAsync(string criteria, int serverSelection, string? serviceId)
    {
        dynamic searcher = Session.CreateUpdateSearcher();
        searcher.ServerSelection = serverSelection;
        if (serviceId is not null) searcher.ServiceID = serviceId;
        dynamic result = searcher.Search(criteria);
        if ((int)result.ResultCode != 2 || (int)result.Warnings.Count != 0) throw new COMException("Recherche Windows Update impossible.");
        var updates = new List<IWindowsUpdateItem>();
        for (var i = 0; i < result.Updates.Count; i++) updates.Add(new Item(result.Updates.Item(i)));
        return Task.FromResult<IReadOnlyList<IWindowsUpdateItem>>(updates);
    }
    private static dynamic Collection(IReadOnlyList<IWindowsUpdateItem> updates)
    {
        dynamic collection = Create("Microsoft.Update.UpdateColl");
        foreach (var update in updates.Cast<Item>()) collection.Add(update.Value);
        return collection;
    }
    public Task DownloadAsync(IReadOnlyList<IWindowsUpdateItem> updates)
    {
        dynamic downloader = Session.CreateUpdateDownloader();
        downloader.Updates = Collection(updates);
        downloader.Download();
        return Task.CompletedTask;
    }
    public Task<WindowsUpdateInstallResult> InstallAsync(IReadOnlyList<IWindowsUpdateItem> updates)
    {
        dynamic installer = Session.CreateUpdateInstaller();
        installer.Updates = Collection(updates);
        dynamic result = installer.Install();
        var count = 0;
        var items = new List<WindowsUpdateItemInstallResult>();
        for (var i = 0; i < updates.Count; i++)
        {
            dynamic own = result.GetUpdateResult(i);
            var succeeded = (int)own.ResultCode == 2;
            if (succeeded) count++;
            items.Add(new(updates[i].Identity, succeeded, (int)own.ResultCode, (int)own.HResult));
        }
        return Task.FromResult(new WindowsUpdateInstallResult(count, (bool)result.RebootRequired, (int)result.ResultCode == 2) { Items = items });
    }
    private sealed class Item(dynamic value) : IWindowsUpdateItem
    {
        internal dynamic Value => value;
        public string Identity => (string)value.Identity.UpdateID + ":" + (int)value.Identity.RevisionNumber;
        public string Title => (string)value.Title;
        public bool IsOptional => (bool)value.BrowseOnly || !(bool)value.AutoSelectOnWebSites;
        public bool IsFirmware => new[] { "BIOS", "firmware", "UEFI", "microprogramme", "micrologiciel" }.Any(term => Title.Contains(term, StringComparison.OrdinalIgnoreCase))
            || (int)value.Type == 2 && string.Equals((string)value.DriverClass, "Firmware", StringComparison.OrdinalIgnoreCase);
        public bool IsFeatureUpgrade
        {
            get
            {
                for (var i = 0; i < value.Categories.Count; i++)
                    if (string.Equals((string)value.Categories.Item(i).CategoryID, UpdateMaintenanceRunner.FeatureCategoryId, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
        }
        public bool EulaAccepted => (bool)value.EulaAccepted;
        public bool IsDownloaded => (bool)value.IsDownloaded;
        public bool IsInstalled => (bool)value.IsInstalled;
        public void AcceptEula() => value.AcceptEula();
    }
}
