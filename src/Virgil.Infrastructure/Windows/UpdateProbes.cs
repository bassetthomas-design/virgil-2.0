using System.Text.Json;
using Virgil.Core.Processes;
using Virgil.Core.Updates;

namespace Virgil.Infrastructure.Windows;

public sealed record WindowsOffer(string Identity, string Title,
    [property: System.Text.Json.Serialization.JsonRequired] bool Driver,
    [property: System.Text.Json.Serialization.JsonRequired] bool Feature,
    [property: System.Text.Json.Serialization.JsonRequired] bool Optional,
    [property: System.Text.Json.Serialization.JsonRequired] bool Firmware)
{
    public UpdateSequenceStep Step(string service)
    {
        var category = Firmware ? "Firmware • fabricant uniquement" : Feature ? "Nouvelle version de Windows"
            : Driver ? "Pilote" : "Logiciel";
        return new("WU:" + Identity, $"{service} • {category} {(Optional ? "facultatif" : "recommandé")} : {Title}",
            Driver ? UpdateComponent.Driver : Feature ? UpdateComponent.WindowsFeatureUpgrade : UpdateComponent.Windows)
        { RequiresOptIn = Optional || Feature, InformationOnly = Firmware };
    }
}

public sealed record UpdateCatalog(
    [property: System.Text.Json.Serialization.JsonRequired] bool Microsoft,
    [property: System.Text.Json.Serialization.JsonRequired] bool Reboot,
    WindowsOffer[] Offers)
{
    public string Service => Microsoft ? "Microsoft Update" : "Windows Update seul";
}

public sealed record DefenderVersions(string Signature, string Engine, string Platform, bool Current)
{
    public string Describe(DefenderVersions? before = null) =>
        $"Signatures : {before?.Signature ?? "?"} → {Signature} ; moteur : {before?.Engine ?? "?"} → {Engine} ; "
        + $"plateforme : {before?.Platform ?? "?"} → {Platform} (Windows Update). "
        + "Seules les signatures sont demandées ; actualité du moteur et de la plateforme à vérifier.";
}

internal sealed class UpdateProbes(IProcessRunner runner)
{
    private async Task<T?> Read<T>(string script, CancellationToken token) where T : class
    {
        try
        {
            var result = await runner.RunAsync(new("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command",
                "$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " + script],
                TimeSpan.FromSeconds(40)), token).ConfigureAwait(false);
            if (result is not { ExitCode: 0, TimedOut: false, Cancelled: false, LaunchError: null }
                || !string.IsNullOrWhiteSpace(result.StandardError)) return null;
            return JsonSerializer.Deserialize<T>(result.StandardOutput);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    public async Task<string?> BlockReasonAsync(CancellationToken token)
    {
        var status = await Read<string>("""
            $busy=Get-CimInstance Win32_Process | Where-Object {
                $_.Name -match 'wan(gp|2gp)' -or ($_.Name -match '^python(w)?(3.*)?\.exe$' -and
                    (!$_.CommandLine -or $_.CommandLine -match 'wangp|wan2gp|wgp\.py'))
            }
            if ($busy) {'"busy"'} elseif ((New-Object -ComObject Microsoft.Update.SystemInfo).RebootRequired) {'"restart"'} else {'"ok"'}
            """, token).ConfigureAwait(false);
        return status switch
        {
            "ok" => null,
            "busy" => "WanGP actif ou activité Python non vérifiable : installation différée.",
            "restart" => "Redémarrage requis avant installation. Redémarrez manuellement puis relancez l’analyse.",
            _ => "Vérification de l’activité et du redémarrage indisponible : installation bloquée."
        };
    }

    public Task<DefenderVersions?> DefenderAsync(CancellationToken token) => Read<DefenderVersions>("""
        $s=Get-MpComputerStatus
        if (!$s.AntivirusSignatureVersion -or !$s.AMEngineVersion -or !$s.AMProductVersion) {throw 'absent'}
        @{Signature=$s.AntivirusSignatureVersion;Engine=$s.AMEngineVersion;Platform=$s.AMProductVersion;
          Current=[bool]($s.AntivirusEnabled -and !$s.DefenderSignaturesOutOfDate -and $s.AntivirusSignatureAge -eq 0)} | ConvertTo-Json -Compress
        """, token);

    public async Task<UpdateCatalog?> CatalogAsync(CancellationToken token)
    {
        var catalog = await Read<UpdateCatalog>("""
            $q=(New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher()
            $id='7971f918-a847-4430-9279-4a52d1efe18d'
            $mu=@((New-Object -ComObject Microsoft.Update.ServiceManager).Services | Where-Object ServiceID -eq $id).Count -gt 0
            if ($mu) {$q.ServerSelection=3; $q.ServiceID=$id}
            $r=$q.Search('IsInstalled=0 and IsHidden=0')
            if ($r.ResultCode -ne 2 -or $r.Warnings.Count -ne 0) {throw 'partial'}
            $offers=@(foreach ($u in $r.Updates) {
                if ($u.Type -notin 1,2) {throw 'unknown'}
                $driver=$u.Type -eq 2
                @{Identity=($u.Identity.UpdateID + ':' + $u.Identity.RevisionNumber);Title=$u.Title; Driver=$driver
                  Optional=[bool]($u.BrowseOnly -or !$u.AutoSelectOnWebSites)
                  Feature=[bool](@($u.Categories | Where-Object CategoryID -eq '3689bdc8-b205-4af4-8d4a-a63924c5e9d5').Count)
                  Firmware=[bool]($u.Title -match 'bios|firmware|uefi|microprogramme|micrologiciel' -or ($driver -and $u.DriverClass -eq 'Firmware'))}
            })
            @{Offers=$offers;Microsoft=$mu;Reboot=(New-Object -ComObject Microsoft.Update.SystemInfo).RebootRequired} | ConvertTo-Json -Depth 4 -Compress
            """, token).ConfigureAwait(false);
        return catalog?.Offers is { } offers && offers.All(o => o != null && !string.IsNullOrWhiteSpace(o.Title)
            && Virgil.Contracts.WindowsUpdateTarget.Valid("software:" + o.Identity))
            && offers.DistinctBy(o => o.Identity, StringComparer.OrdinalIgnoreCase).Count() == offers.Length
            ? catalog with { Offers = offers.Select(offer => offer with { Title = ManualUpdateSummary.RepairTitle(offer.Title) }).ToArray() }
            : null;
    }
}
