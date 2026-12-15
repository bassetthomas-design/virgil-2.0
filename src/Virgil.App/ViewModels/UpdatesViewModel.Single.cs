using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.Input;
using Virgil.App.Animation;
using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Updates;
using Virgil.Core.Reports;

namespace Virgil.App.ViewModels;

public partial class UpdatesViewModel
{
    public ObservableCollection<UpdateTextCardViewModel> SingleCards { get; } = new();
    public IEnumerable<UpdateTextCardViewModel> SourceCards => SingleCards.Where(c => c.Step?.Component is not (UpdateComponent.Winget or UpdateComponent.Driver));
    public IEnumerable<UpdateTextCardViewModel> DriverSourceCards => SingleCards.Where(c => c.Step?.Component == UpdateComponent.Driver);
    public string SingleSourceSummary { get; private set; } = string.Empty;

    private void MergeSingleApplications()
    {
        // The current screen scan is enough: no sequence scan or source refresh here.
        SingleCards.Clear();
        foreach (var item in _lastItems)
        {
            var step = new UpdateSequenceStep(item.Id, item.Name, UpdateComponent.Winget, item);
            var available = UpdateSequenceService.IsSingleTarget(step);
            var reason = available ? "Cette mise à jour reste à installer."
                : DriverOfficialPackageCatalog.IsFirmware(item)
                    ? UpdateSequenceService.BiosInformationMessage
                : item.RiskLevel == UpdateRiskLevel.CriticalInformationOnly
                    ? "Cet élément est présenté pour information ; aucune installation automatique n'est proposée."
                : DriverOfficialPackageCatalog.IsDriverPackage(item)
                    ? "Ce pilote exige une méthode officielle automatique et un point de restauration vérifié ; examinez les pilotes pour connaître la voie disponible."
                : item.Status == UpdateItemStatus.InformationOnly && !string.IsNullOrWhiteSpace(item.Message) ? item.Message
                    : "Cet élément ne peut pas être mis à jour automatiquement ; relancez l'analyse pour confirmer sa version.";
            AddSingleCard(new(step, false, false, reason)
                { VerifiedStatus = available ? "reste à installer" : DriverCardSummary.Unsupported });
        }
        RefreshSingleState();
    }
    private UpdateTextCardViewModel AddSingleCard(UpdateSequenceStepResult outcome)
    {
        var key = SequenceStepKey(outcome.Step);
        var card = SingleCards.FirstOrDefault(c => c.Key == key);
        if (card is not null) return card;
        if (outcome.Step.Component == UpdateComponent.Store
            && outcome.Step.Id is not (StoreUpdateService.PartialStepId or StoreUpdateService.StatusStepId)
            && string.IsNullOrWhiteSpace(outcome.Step.Application?.AvailableVersion))
            outcome = outcome with { VerifiedStatus = DriverCardSummary.Unsupported, Message = "La version proposée ne peut pas être confirmée." };
        card = new(string.Empty) { Step = outcome.Step, Status = outcome.VerifiedStatus ?? "reste à installer", Detail = SteamGameDetail(outcome), Busy = _operationInProgress };
        SingleCards.Add(card);
        return card;
    }
    private void ApplyScannedSteamCards(IReadOnlyList<UpdateSequenceStepResult> steamCards)
    {
        foreach (var card in SingleCards.Where(card => card.Step is { Component: UpdateComponent.Launcher } step
            && (step.Id == "Steam" || step.Id.StartsWith("SteamGame:", StringComparison.Ordinal))).ToArray())
            SingleCards.Remove(card);
        foreach (var outcome in steamCards)
            AddSingleCard(outcome);
    }

    public const string StoreUpdatesUri = "ms-windows-store://downloadsandupdates";
    public const string SteamDownloadsUri = "steam://open/downloads";

    [RelayCommand]
    private async Task OpenStoreAsync(CancellationToken cancellationToken)
    {
        if (_operationInProgress) return;

        const string failure = "Ouverture du Microsoft Store impossible.";
        try
        {
            var result = await LaunchUriAsync(StoreUpdatesUri, cancellationToken);
            VirgilMessageRequested?.Invoke(result.Started && result.LaunchError is null
                ? "Microsoft Store ouvert.\nVirgil ne lance aucune installation." : failure);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch { VirgilMessageRequested?.Invoke(failure); }
    }

    [RelayCommand]
    private async Task OpenSteamAsync(CancellationToken cancellationToken)
    {
        if (_operationInProgress) return;

        const string failure = "Ouverture de Steam impossible.";
        try
        {
            if (_sequenceService == null || !await _sequenceService.OpenSteamDownloadsAsync(cancellationToken))
            {
                VirgilMessageRequested?.Invoke(failure + " Exécutable Valve non vérifié ou indisponible.");
                return;
            }
            VirgilMessageRequested?.Invoke("Steam ouvert.\nVirgil ne lance aucune installation.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch { VirgilMessageRequested?.Invoke(failure); }
    }

    private void LoadSingleSourceCards()
    {
        if (_sequenceService is null) return;
        foreach (var outcome in _sequenceService.SingleItems)
        {
            // The software route already owns duplicate Microsoft Store applications.
            if (outcome.Step.Component == UpdateComponent.Store && SingleCards.Any(c => c.Step?.Component == UpdateComponent.Winget
                && string.Equals(c.Step.Application?.Id, outcome.Step.Id, StringComparison.OrdinalIgnoreCase))) continue;
            AddSingleCard(outcome);
        }
        RefreshSingleState();
    }
    private void ApplySingleSequenceResults(UpdateSequenceResult result)
    {
        foreach (var outcome in result.Steps.Where(r => r.Step.Component is UpdateComponent.Winget or UpdateComponent.Driver or UpdateComponent.Store or UpdateComponent.Launcher
            && r.Step.Id is not ("drivers" or "store" or "launchers")))
        {
            var shown = Operation.Steps.FirstOrDefault(c => c.Key == SequenceStepKey(outcome.Step));
            if (shown is null) continue;
            var card = AddSingleCard(outcome.Step.Id.StartsWith("SteamGame:", StringComparison.Ordinal)
                ? outcome with { Step = outcome.Step with { InformationOnly = true } } : outcome);
            card.Status = shown.Status == "Non lancée" ? "non lancée" : shown.Status;
            card.Detail = shown.Detail;
        }
        RefreshSingleState();
    }
    private void RefreshSingleState()
    {
        foreach (var card in SingleCards) card.Busy = _operationInProgress;
        var lines = new List<string>();
        foreach (var component in new[] { UpdateComponent.Winget, UpdateComponent.Store, UpdateComponent.Driver, UpdateComponent.Launcher })
        {
            var cards = SingleCards.Where(c => c.Step?.Component == component).ToArray();
            if (cards.Length == 0) continue;
            var active = cards.Where(c => (!c.Step!.IsInformational || c.Step.Id is "driver-read" or StoreUpdateService.PartialStepId)
                && c.Status != DriverCardSummary.Unsupported).ToArray();
            var priority = new[] { "bloquée", "en erreur", "reste à installer", "non lancée", "indisponible", StoreUpdateService.PartialStatus, "à vérifier", "redémarrage nécessaire", "mis à jour", "à jour", "à jour selon Steam" };
            foreach (var card in active.Where(c => !priority.Contains(c.Status))) card.Status = "à vérifier";
            var needsVerification = cards.Any(c => !c.Step!.IsInformational && c.Status == DriverCardSummary.Unsupported);
            var status = priority.FirstOrDefault(s => active.Any(c => c.Status == s))
                ?? (active.Length == 0 && !needsVerification ? "à jour" : "à vérifier");
            var counts = new List<string>();
            foreach (var value in new[] { "mis à jour", "à jour", "à jour selon Steam", "en erreur", "bloquée", "reste à installer", "non lancée", "indisponible", StoreUpdateService.PartialStatus, "à vérifier", "redémarrage nécessaire", DriverCardSummary.Unsupported })
            {
                var count = cards.Count(c => c.Status == value
                    && (!c.Step!.IsInformational || c.Step.Id is "driver-read" or StoreUpdateService.PartialStepId
                        || value == DriverCardSummary.Unsupported));
                if (count == 0) continue;
                var label = count > 1 ? value switch { "reste à installer" => "restent à installer", "non lancée" => "non lancées", "bloquée" => "bloquées", _ => value } : value;
                counts.Add(count + " " + label);
            }
            lines.Add(SourceTitle(component) + " : " + status + (status != "à jour" && counts.Count > 0 ? " — " + string.Join(", ", counts) : string.Empty));
        }
        SingleSourceSummary = string.Join("\n", lines);
        OnPropertyChanged(nameof(SingleSourceSummary));
        OnPropertyChanged(nameof(SourceCards));
        OnPropertyChanged(nameof(DriverSourceCards));
        RunSingleCommand.NotifyCanExecuteChanged();
    }
    private bool CanRunSingle(UpdateSequenceStep? step)
    {
        if (_operationInProgress || _sequenceService is null || step is null) return false;
        var card = SingleCards.FirstOrDefault(c => c.Key == SequenceStepKey(step));
        return card?.CanUpdate == true && card.Step == step;
    }
    [RelayCommand(CanExecute = nameof(CanRunSingle))]
    private async Task RunSingleAsync(UpdateSequenceStep? step)
    {
        if (!CanRunSingle(step)) return;
        var card = SingleCards.First(c => c.Key == SequenceStepKey(step!));
        var target = card.Step! with { IsSingleItem = true };
        if (!BeginOperation("Préparation de la mise à jour de " + target.Title + "…")) return;
        Operation.Start(StatusText, immediately: true, nonInterruptible: true);
        _confirmedSequenceSteps = [target];
        _sequenceWasCancelled = false;
        _sequenceFinalSummary = null;
        IsSequencePreview = false;
        try
        {
            var preview = _sequenceService!.CreatePreview([target]);
            ValidationTitle = preview.Title;
            var item = target.Application;
            var versions = item is not null && !string.IsNullOrWhiteSpace(item.AvailableVersion)
                ? (string.IsNullOrWhiteSpace(item.InstalledVersion) ? "version non disponible" : item.InstalledVersion) + " → " + item.AvailableVersion
                : "version non disponible";
            ValidationDetails = target.Title + "\n" + versions + "\n" + card.MethodText;
            ValidationCommand = string.Join("\n", preview.Effects);
            ValidationSafety = (UpdateSequenceService.IsElevated(target.Component)
                ? "Un point de restauration de la session doit être vérifié. Un point de restauration récent (moins de 24 h) pourra être réutilisé si Windows refuse d'en créer un. " : string.Empty)
                + "Aucun redémarrage automatique.";
            ExecuteLabel = "Mettre à jour";
            SkipLabel = "ANNULER";
            IsCancelSequenceVisible = false;
            ValidationCoreState = VirgilCoreState.SensitiveAction;
            var decision = new TaskCompletionSource<UpdateDecision>();
            _activeDecision = decision;
            IsValidationOpen = true;
            if (await decision.Task != UpdateDecision.Execute || _operationCancellation!.IsCancellationRequested)
            {
                card.Status = "non lancée"; card.Detail = "Non lancée : annulation avant le début."; return;
            }
            var level = preview.RiskLevel == RiskLevel.Sensitive ? ConfirmationLevel.Reinforced : ConfirmationLevel.Simple;
            var plan = _confirmationService.Issue(preview, new(level, null));
            var session = _operationCancellation;
            var accepting = true;
            Operation.SetStep(card.Key, card.Title, "En cours", card.MethodText);
            var result = await _sequenceService.ExecuteAsync([target], plan, new Progress<UpdateSequenceProgress>(progress =>
            {
                if (!accepting || !ReferenceEquals(session, _operationCancellation) || Operation.IsCancelling) return;
                _isWaitingForSteam = progress.Component == UpdateComponent.Launcher && progress.Status == LauncherCardSummary.Waiting;
                Operation.IsNonInterruptible = !_isWaitingForSteam;
                Operation.Commentary = progress.Status;
                SequenceStepText = progress.Status;
            }), session!.Token);
            accepting = false;
            _sequenceWasCancelled = result.WasCancelled;
            RebootRequired |= result.RebootRequired;
            var own = result.Steps.FirstOrDefault(r => r.Step.Component == target.Component && r.Step.Id == target.Id);
            if (target.Component == UpdateComponent.Winget)
            {
                var verification = own?.VerifiedStatus == "non lancée"
                    ? (Sources: (IReadOnlyList<UpdateSourceVerification>)Array.Empty<UpdateSourceVerification>(), Applications: (UpdateScanReport?)null)
                    : await ReadFinalVerificationsAsync(result);
                var state = WingetCardResult(target, own, verification.Applications);
                card.Status = result.WasRefused ? "bloquée" : state.Status == "Non lancée" ? "non lancée" : state.Status;
                card.Detail = result.WasRefused ? result.Message : own?.VerifiedStatus == "non lancée" ? own.Message : state.Status == "mis à jour" ? own?.Message ?? state.Detail
                    : own is not null && state.Status is "en erreur" or "bloquée" && !own.Succeeded
                        ? Regex.Replace(own.Message, @"(?<![\p{L}\p{N}_.-])" + Regex.Escape(target.Id) + @"(?![\p{L}\p{N}_.-])", "cette application", RegexOptions.IgnoreCase)
                        : state.Detail;
                foreach (var itemAfter in verification.Applications?.Items ?? [])
                    AddSingleCard(new(new(itemAfter.Id, itemAfter.Name, UpdateComponent.Winget, itemAfter), false, false,
                        "Cette application reste proposée.") { VerifiedStatus = "reste à installer" });
            }
            else
            {
                card.Status = result.WasRefused ? "bloquée" : own is null ? "non lancée"
                    : UpdateSequenceService.IsSafetyBlocked(own) ? "bloquée" : own.VerifiedStatus
                        ?? (own.WasUnavailable ? "indisponible" : own.Succeeded ? "à vérifier" : "en erreur");
                card.Detail = own?.Message ?? (result.WasRefused ? result.Message : "Aucun résultat confirmé. Non lancée.");
                if (target.Application is not null && own?.Succeeded == true && target.Component is UpdateComponent.Driver or UpdateComponent.Launcher)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    try
                    {
                        var check = await _scanService.ScanAsync(UpdateScanRequest.DeepPreview with { IncludeDriverInventory = false }, null, timeout.Token).WaitAsync(timeout.Token);
                        if (!check.Winget.IsAvailable || check.Errors.Count > 0) { card.Status = "indisponible"; card.Detail = "Installation exécutée ; contrôle final de cet élément indisponible."; }
                        else if (check.Items.Any(itemAfter => itemAfter.Id == target.Application.Id && itemAfter.Status == UpdateItemStatus.Available))
                        { card.Status = "reste à installer"; card.Detail = "Cet élément reste proposé au contrôle final."; }
                        else if (target.Component == UpdateComponent.Launcher && target.Id != "Steam")
                        { card.Status = own.VerifiedStatus ?? "à vérifier"; card.Detail = own.Message; }
                    }
                    catch { card.Status = "indisponible"; card.Detail = "Installation exécutée ; contrôle final de cet élément indisponible."; }
                }
                foreach (var other in result.Steps.Where(r => r.Step.Component is UpdateComponent.Driver or UpdateComponent.Launcher && r.Step.Id != target.Id))
                    AddSingleCard(other);
            }
            if (own?.Succeeded == true && target.Application is not null
                && (target.Component is UpdateComponent.Winget or UpdateComponent.Driver || target.Component == UpdateComponent.Launcher && target.Id != "Steam"))
            {
                // A single final check owns all visible cards for this same package.
                foreach (var other in SingleCards.Where(c => !ReferenceEquals(c, card) && c.Step is not null && !c.Step.IsInformational
                    && c.Step.Component is UpdateComponent.Winget or UpdateComponent.Driver or UpdateComponent.Launcher
                    && string.Equals(c.Step.Application?.Id, target.Application.Id, StringComparison.OrdinalIgnoreCase)))
                { other.Status = card.Status; other.Detail = card.Detail; }
            }
            Operation.SetStep(card.Key, card.Title, card.Status, card.Detail);
            RefreshSingleState();
            _sequenceReport = card.Title + " : " + card.Status + "\n" + SingleSourceSummary;
            IReadOnlyList<string> errors = own is { WasSkipped: false, Succeeded: false } && !result.WasRefused
                ? [card.Title + " : " + card.Detail] : [];
            _executionErrors = errors;
            await PersistReportAsync(new ReportEntry
            {
                Kind = ReportKind.Updates, Module = "Mises à jour", Title = "Mettre à jour " + card.Title,
                Summary = card.Title + " : " + card.Status, SimpleView = _sequenceReport, RestartRequired = RebootRequired,
                Severity = card.Status is "mis à jour" or "à jour" ? ReportSeverity.Success : ReportSeverity.Warning,
                Errors = errors,
                ExecutedActions = own is null || own.WasSkipped || result.WasRefused ? [] : [new ReportAction
                { Name = card.Title, Result = card.Detail, Status = own.Succeeded ? ReportActionStatus.Executed : ReportActionStatus.Failed,
                    TechnicalDetails = own.TechnicalDetails ?? string.Empty }]
            });
        }
        catch (OperationCanceledException) { card.Status = "non lancée"; card.Detail = "Non lancée : annulation avant le début."; }
        catch (ConfirmationRefusedException) { card.Status = "bloquée"; card.Detail = "Confirmation refusée. Aucune action lancée."; }
        catch { card.Status = "indisponible"; card.Detail = "Le résultat de cette mise à jour n'a pas pu être vérifié."; }
        finally
        {
            _isWaitingForSteam = false;
            RefreshSingleState();
            StatusText = card.Title + " : " + card.Status;
            _sequenceFinalSummary = StatusText + "\n" + SingleSourceSummary;
            EndOperation();
        }
    }
}
