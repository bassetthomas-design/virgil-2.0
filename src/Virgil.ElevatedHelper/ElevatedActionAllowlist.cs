using Virgil.Contracts;

namespace Virgil.ElevatedHelper;

public sealed class ElevatedActionAllowlist
{
    // Typed registry operation: its fixed handler never accepts a command or registry path.
    public bool AllowsStartupApproval(ElevatedInterventionRequest request) =>
        request.ActionId == InterventionId.SetStartupApproval && request.StartupApproval is { } payload && payload.IsValid();

    // Fixed helper-owned script: no request data, registry path or command interpolation.
    internal const string StartupRestorePointScript = """
        $ErrorActionPreference='Stop'
        $description='Virgil démarrage '+[guid]::NewGuid().ToString('N')
        $r=Invoke-CimMethod -Namespace root/default -ClassName SystemRestore -MethodName CreateRestorePoint -Arguments @{
        Description=$description
        RestorePointType=[uint32]12
        EventType=[uint32]100
        }
        if($r.ReturnValue -ne 0){exit 1}
        $found=@(Get-CimInstance -Namespace root/default -ClassName SystemRestore)
        if(-not ($found.Description -contains $description)){exit 2}
        Write-Output 'VIRGIL_RESTORE_POINT_VERIFIED'
        """;
    public bool IsMaintenanceAllowed(InterventionId id, string identity) =>
        UpdateMaintenanceRunner.Handles(id) && UpdateMaintenanceRunner.ValidIdentity(id, identity);

    public bool TryGet(InterventionId actionId, string systemDrive, out ElevatedActionSpec spec)
    {
        spec = actionId switch
        {
            InterventionId.CreateStartupRestorePoint => Spec(actionId, reboot: false,
                Command("powershell.exe", "-NoProfile", "-NonInteractive", "-Command", StartupRestorePointScript)),
            InterventionId.VerifyHealth when IsValidSystemDrive(systemDrive) => Spec(actionId, false,
                Command("sfc.exe", "/verifyonly"),
                Command("dism.exe", "/Online", "/Cleanup-Image", "/CheckHealth", "/English"),
                Command("chkdsk.exe", systemDrive, "/scan"), Command("virgil-services")),
            InterventionId.VerifyHealthDeep when IsValidSystemDrive(systemDrive) => Spec(actionId, false,
                Command("sfc.exe", "/verifyonly"),
                Command("dism.exe", "/Online", "/Cleanup-Image", "/CheckHealth", "/English"),
                Command("dism.exe", "/Online", "/Cleanup-Image", "/ScanHealth", "/English"),
                Command("chkdsk.exe", systemDrive, "/scan"), Command("virgil-services")),
            InterventionId.SfcVerifyOnly => Spec(actionId, false, Command("sfc.exe", "/verifyonly")),
            InterventionId.DismCheckHealth => Spec(actionId, false, Command("dism.exe", "/Online", "/Cleanup-Image", "/CheckHealth", "/English")),
            InterventionId.CheckServices => Spec(actionId, false, Command("virgil-services")),
            InterventionId.CreateRestorePoint => Spec(actionId, false, Command("virgil-restore-point")),
            InterventionId.RestartWindowsUpdate => Spec(actionId, false, Command("virgil-update")),
            InterventionId.ResetWindowsUpdate => Spec(actionId, reboot: false, Command("virgil-update-reset")),
            InterventionId.CleanWindowsUpdateCache => Spec(actionId, reboot: false, Command("virgil-wu-download-cleanup")),
            InterventionId.CleanDeliveryOptimizationCache => Spec(actionId, reboot: false,
                Command("powershell.exe", "-NoProfile", "-NonInteractive", "-Command", "Delete-DeliveryOptimizationCache", "-Force")),
            InterventionId.CleanWindowsOld => Spec(actionId, reboot: false, Command("cleanmgr.exe", "/autoclean")),
            InterventionId.CleanComponentStore => Spec(actionId, reboot: false,
                Command("dism.exe", "/Online", "/Cleanup-Image", "/StartComponentCleanup")),
            InterventionId.ResetStoreCache => Spec(actionId, reboot: false, Command("wsreset.exe")),
            InterventionId.RestartAudio => Spec(actionId, false, Command("virgil-audio")),
            InterventionId.ResetPrintQueue => Spec(actionId, false, Command("virgil-print")),
            InterventionId.FlushDns => Spec(actionId, reboot: false, Command("ipconfig.exe", "/flushdns")),
            InterventionId.RenewIp => Spec(actionId, reboot: false,
                Command("ipconfig.exe", "/release"),
                Command("ipconfig.exe", "/renew")),
            InterventionId.ResetWinsock => Spec(actionId, reboot: true, Command("netsh.exe", "winsock", "reset")),
            InterventionId.ResetTcpIp => Spec(actionId, reboot: true, Command("netsh.exe", "int", "ip", "reset")),
            InterventionId.SfcScan => Spec(actionId, reboot: true, Command("sfc.exe", "/scannow")),
            InterventionId.DismScanHealth => Spec(actionId, reboot: false,
                Command("dism.exe", "/Online", "/Cleanup-Image", "/ScanHealth")),
            InterventionId.DismRestoreHealth => Spec(actionId, reboot: true,
                Command("dism.exe", "/Online", "/Cleanup-Image", "/RestoreHealth")),
            InterventionId.ChkdskOnlineScan when IsValidSystemDrive(systemDrive) => Spec(actionId, reboot: false,
                Command("chkdsk.exe", systemDrive, "/scan")),
            InterventionId.ScheduleSystemDiskCheck when IsValidSystemDrive(systemDrive) => Spec(actionId, reboot: true,
                Command("fsutil.exe", "dirty", "set", systemDrive)),
            _ => new ElevatedActionSpec(actionId, false, Array.Empty<ElevatedCommandSpec>(), false)
        };

        if (spec.Commands.Count > 0 && IsSafe(spec))
        {
            spec = spec with { Commands = spec.Commands.Select(command => command with
            {
                NonInterruptible = actionId is InterventionId.SfcScan or InterventionId.DismRestoreHealth or
                    InterventionId.DismScanHealth or InterventionId.ResetWinsock or InterventionId.ResetTcpIp or
                    InterventionId.CreateRestorePoint or InterventionId.CreateStartupRestorePoint or InterventionId.RenewIp or
                    InterventionId.RestartWindowsUpdate or InterventionId.RestartAudio or InterventionId.ResetPrintQueue or InterventionId.FlushDns ||
                    actionId is InterventionId.ResetStoreCache or InterventionId.ScheduleSystemDiskCheck or InterventionId.ResetWindowsUpdate or
                    InterventionId.CleanDeliveryOptimizationCache or InterventionId.CleanComponentStore || command.Arguments.Contains("/ScanHealth")
            }).ToArray() };
            return true;
        }
        return false;
    }

    public static bool IsValidSystemDrive(string value)
    {
        return value.Length == 2 &&
            value[1] == ':' &&
            value[0] is >= 'A' and <= 'Z';
    }

    private static ElevatedActionSpec Spec(
        InterventionId actionId,
        bool reboot,
        params ElevatedCommandSpec[] commands)
    {
        return new ElevatedActionSpec(actionId, true, commands, reboot);
    }

    private static ElevatedCommandSpec Command(string fileName, params string[] arguments)
    {
        return new ElevatedCommandSpec(fileName, arguments);
    }

    private static bool IsSafe(ElevatedActionSpec spec)
    {
        if (spec.ActionId == InterventionId.CreateStartupRestorePoint)
            return spec.Commands.Count == 1 && spec.Commands[0].FileName == "powershell.exe" &&
                spec.Commands[0].Arguments.SequenceEqual(new[] { "-NoProfile", "-NonInteractive", "-Command", StartupRestorePointScript });
        foreach (var command in spec.Commands)
        {
            if (command.FileName.Contains('\\') ||
                command.FileName.Contains('/') ||
                command.Arguments.Any(IsForbiddenArgument))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsForbiddenArgument(string argument)
    {
        return argument.Contains('&') ||
            argument.Contains('|') ||
            argument.Contains(';') ||
            argument.Equals("/f", StringComparison.OrdinalIgnoreCase) ||
            argument.Equals("/r", StringComparison.OrdinalIgnoreCase) ||
            argument.Equals("/x", StringComparison.OrdinalIgnoreCase) ||
            argument.Equals("/ResetBase", StringComparison.OrdinalIgnoreCase) ||
            argument.Contains("takeown", StringComparison.OrdinalIgnoreCase) ||
            argument.Contains("icacls", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record ElevatedActionSpec(
    InterventionId ActionId,
    bool RequiresAdministrator,
    IReadOnlyList<ElevatedCommandSpec> Commands,
    bool RebootRequiredOnSuccess);

public sealed record ElevatedCommandSpec(
    string FileName,
    IReadOnlyList<string> Arguments)
{
    public bool NonInterruptible { get; init; }
}
