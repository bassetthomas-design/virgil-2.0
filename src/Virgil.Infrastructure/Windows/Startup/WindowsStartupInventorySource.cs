using Microsoft.Win32;
using Virgil.Core.Startup;
using System.Xml.Linq;
using Virgil.Infrastructure.Processes;

namespace Virgil.Infrastructure.Windows.Startup;

/// <summary>Inventaire en lecture seule. Les signatures inconnues ne sont jamais présentées comme valides.</summary>
public sealed class WindowsStartupInventorySource : IStartupInventorySource
{
    private readonly IPackagedStartupReader _packaged;
    private readonly IScheduledTaskReader _scheduled;

    public WindowsStartupInventorySource(IPackagedStartupReader? packaged = null)
        : this(packaged, null)
    {
    }

    public WindowsStartupInventorySource(IPackagedStartupReader? packaged, IScheduledTaskReader? scheduled)
    {
        var runner = new ProcessRunner();
        _packaged = packaged ?? new WindowsPackagedStartupReader(runner);
        _scheduled = scheduled ?? new WindowsScheduledTaskReader(runner);
    }

    public Task<StartupInventory> ReadAsync(CancellationToken cancellationToken) => Task.Run(() => Read(cancellationToken), cancellationToken);

    private async Task<StartupInventory> Read(CancellationToken token)
    {
        var items = new List<StartupItem>();
        var warnings = new List<string>();
        var runInventory = ReadRunEntries(new WindowsStartupRegistryReader(), token);
        warnings.AddRange(runInventory.Warnings);
        foreach (var entry in runInventory.Items)
            items.Add(Item(entry.Name, entry.Source, entry.Path, entry.State) with { ApprovalTarget = entry.ApprovalTarget });
        var policies = ReadPolicyEntries(ReadPolicyRun, token);
        items.AddRange(policies.Items);
        warnings.AddRange(policies.Warnings);
        foreach (var folder in new[] { Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup })
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var path = Environment.GetFolderPath(folder);
                if (!Directory.Exists(path)) continue;
                var hive = folder == Environment.SpecialFolder.Startup ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var approved = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder", false);
                foreach (var file in Directory.EnumerateFiles(path).Where(f => !string.Equals(System.IO.Path.GetFileName(f), "desktop.ini", StringComparison.OrdinalIgnoreCase)))
                    items.Add(Item(System.IO.Path.GetFileName(file), "Dossier Démarrage · " + (folder == Environment.SpecialFolder.Startup ? "Compte actuel" : "Tous les comptes"), file, State(approved?.GetValue(System.IO.Path.GetFileName(file)) as byte[]), directFile: true) with { ApprovalTarget = new(hive == RegistryHive.CurrentUser ? StartupApprovalHive.CurrentUser : StartupApprovalHive.LocalMachine, StartupApprovalKind.StartupFolder, System.IO.Path.GetFileName(file)) });
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            { warnings.Add("Dossier Démarrage inaccessible : " + (folder == Environment.SpecialFolder.Startup ? "compte actuel." : "tous les comptes.")); }
        }
        var tasks = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "Tasks");
        var taskInventory = await ReadScheduledTasksAsync(_scheduled, tasks, token).ConfigureAwait(false);
        items.AddRange(taskInventory.Items);
        warnings.AddRange(taskInventory.Warnings);
        try
        {
            var packaged = await _packaged.ReadAsync(token).ConfigureAwait(false);
            items.AddRange(packaged.Items);
            warnings.AddRange(packaged.Warnings);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            warnings.Add("Applis du Microsoft Store au démarrage : lecture impossible.");
        }
        return new(StartupInventoryMerger.Merge(items), warnings);
    }
    public static StartupInventory ReadRunEntries(IStartupRegistryReader reader, CancellationToken token = default)
    {
        var items = new List<StartupItem>();
        var warnings = new List<string>();
        foreach (var hive in new[] { StartupApprovalHive.CurrentUser, StartupApprovalHive.LocalMachine })
        foreach (var is32Bit in hive == StartupApprovalHive.CurrentUser ? new[] { false } : new[] { false, true })
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var value in reader.ReadRun(hive, is32Bit))
                {
                    var kind = hive == StartupApprovalHive.LocalMachine && is32Bit ? StartupApprovalKind.Run32 : StartupApprovalKind.Run;
                    var source = hive == StartupApprovalHive.CurrentUser ? "Compte actuel · Registre Run"
                        : $"Tous les comptes · Registre Run ({(is32Bit ? "32" : "64")} bits)";
                    items.Add(new(value.Name, source, value.Command, State(value.Approval), "Éditeur inconnu", "Non vérifiée",
                        "Impact au démarrage non mesuré", new(hive, kind, value.Name)));
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            { warnings.Add("Clé Run inaccessible : " + hive + (is32Bit ? " (32 bits)." : ".")); }
        }
        return new(StartupInventoryMerger.Merge(items), warnings);
    }

    public static StartupInventory ReadPolicyEntries(
        Func<StartupApprovalHive, IReadOnlyList<StartupRunValue>> read, CancellationToken token)
    {
        var items = new List<StartupItem>();
        var warnings = new List<string>();
        foreach (var hive in new[] { StartupApprovalHive.CurrentUser, StartupApprovalHive.LocalMachine })
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var value in read(hive))
                    items.Add(Item(value.Name, "Clé Run (stratégie)", value.Command, "Activé"));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                warnings.Add("Clé Run (stratégie) inaccessible : " + hive + ".");
            }
        }
        return new(items, warnings);
    }

    private static IReadOnlyList<StartupRunValue> ReadPolicyRun(StartupApprovalHive hive)
    {
        var registryHive = hive == StartupApprovalHive.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
        using var root = RegistryKey.OpenBaseKey(registryHive, RegistryView.Registry64);
        using var run = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run", false);
        return run?.GetValueNames().Select(name => new StartupRunValue(name,
            run.GetValue(name) as string ?? "Chemin indisponible", null)).ToArray() ?? [];
    }

    public static async Task<StartupInventory> ReadScheduledTasksAsync(IScheduledTaskReader reader, string folder, CancellationToken token)
    {
        StartupInventory scheduled;
        try
        {
            scheduled = await reader.ReadAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            scheduled = new([], [WindowsScheduledTaskReader.ReadWarning]);
        }

        var xml = new List<StartupItem>();
        var warnings = new List<string>();
        ReadTasks(folder, folder, xml, warnings, token);
        if (!scheduled.Warnings.Contains(WindowsScheduledTaskReader.ReadWarning, StringComparer.Ordinal))
            warnings.RemoveAll(warning => warning == WindowsScheduledTaskReader.ReadWarning);
        return new(scheduled.Items.Concat(xml).DistinctBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            scheduled.Warnings.Concat(warnings).Distinct(StringComparer.Ordinal).ToArray());
    }

    private static StartupItem Item(string name, string source, string path, string state, bool directFile = false)
    {
        var metadata = StartupFileMetadata.Read(path, directFile);
        return new(name, source, metadata.Path, state, metadata.Publisher, metadata.Signature, "Impact au démarrage non mesuré");
    }
    public static string State(byte[]? value) => value is { Length: >= 12 } ? value[0] switch
    { 2 or 6 => "Activé", 3 or 7 => "Désactivé", _ => "État inconnu" } : "État inconnu";
    private static void ReadTasks(string folder, string root, List<StartupItem> items, List<string> warnings, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!Directory.Exists(folder)) return;
            var relativeFolder = Path.GetRelativePath(root, folder);
            var taskFolder = relativeFolder == "." ? @"\" : @"\" + relativeFolder.Replace(Path.DirectorySeparatorChar, '\\') + @"\";
            foreach (var path in Directory.EnumerateFiles(folder))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var document = XDocument.Load(path);
                    var ns = document.Root?.Name.Namespace ?? XNamespace.None;
                    var logon = document.Descendants(ns + "LogonTrigger").Any();
                    if (!logon && !document.Descendants(ns + "BootTrigger").Any()) continue;
                    var source = logon ? WindowsScheduledTaskReader.Source : WindowsScheduledTaskReader.BootSource;
                    var command = document.Descendants(ns + "Exec").Elements(ns + "Command").Select(e => e.Value).FirstOrDefault() ?? "Commande indisponible";
                    var disabled = document.Descendants(ns + "Settings").Elements(ns + "Enabled").Any(e => e.Value == "false");
                    items.Add(Item(System.IO.Path.GetFileName(path), source, command, disabled ? "Désactivé" : "Activé", directFile: true)
                        with { TaskFolder = taskFolder });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
                { warnings.Add("Une tâche planifiée est illisible."); }
            }
            foreach (var child in Directory.EnumerateDirectories(folder)) ReadTasks(child, root, items, warnings, token);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { warnings.Add(WindowsScheduledTaskReader.ReadWarning); }
    }
}
