using CommunityToolkit.Mvvm.ComponentModel;
using Virgil.App.Speech;
using Virgil.Contracts;
using Virgil.Core.Settings;

namespace Virgil.App.ViewModels;

public sealed class ToneSettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private string _tone;
    private string _status = string.Empty;
    private bool _saving;

    public ToneSettingsViewModel(ISettingsService settings)
    {
        _settings = settings;
        _tone = VirgilTone.Normalize(_settings.Current.VirgilTone);
        VirgilToneState.Set(_tone);
    }

    public bool IsSobre => _tone == VirgilTone.Sobre;
    public bool IsTaquin => _tone == VirgilTone.Taquin;
    public bool IsCynique => _tone == VirgilTone.Cynique;
    public bool CanSelectTone => !_saving;

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public async Task SelectToneAsync(string tone, bool isChecked)
    {
        if (!isChecked || _saving) return;

        var settings = _settings.Current;
        var selectedTone = VirgilTone.Normalize(tone);
        if (selectedTone == VirgilTone.Normalize(settings.VirgilTone)) return;

        _saving = true;
        OnPropertyChanged(nameof(CanSelectTone));
        try
        {
            await _settings.SaveAsync(settings with { VirgilTone = selectedTone }, default);
            _tone = selectedTone;
            VirgilToneState.Set(_tone);
            Status = "Ton enregistré.";
        }
        catch (Exception)
        {
            Status = "Impossible d’enregistrer le ton. Le choix précédent reste actif.";
        }
        finally
        {
            OnPropertyChanged(nameof(IsSobre));
            OnPropertyChanged(nameof(IsTaquin));
            OnPropertyChanged(nameof(IsCynique));
            _saving = false;
            OnPropertyChanged(nameof(CanSelectTone));
        }
    }
}
