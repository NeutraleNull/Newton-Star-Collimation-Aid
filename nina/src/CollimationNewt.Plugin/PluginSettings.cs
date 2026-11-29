using System.ComponentModel;
using System.Runtime.CompilerServices;
using CollimationNewt.Core;
using CollimationNewt.Core.Optics;
using NINA.Profile;
using NINA.Profile.Interfaces;

namespace CollimationNewt.Plugin;

/// <summary>Per-profile plugin settings (stored in the active NINA profile under the plugin GUID).
/// The plugin manifest (options page) and the dock panel each hold an instance; a change made through one
/// is announced by all of them, so both views and the capture loop see it.</summary>
public sealed class PluginSettings : INotifyPropertyChanged {
    public static readonly Guid PluginGuid = Guid.Parse("a86c552b-dfda-4815-90ae-9ce74eec4a08");
    // Both instances live as long as N.I.N.A. (MEF singletons), so the static subscription does not leak.
    static event Action<string> SettingChanged;
    readonly IProfileService _profile;
    readonly PluginOptionsAccessor _acc;

    public PluginSettings(IProfileService profile) {
        _profile = profile;
        _acc = new PluginOptionsAccessor(profile, PluginGuid);
        profile.ProfileChanged += (_, _) => { UpdateLanguage(); Raise(null); };
        // N.I.N.A. raises LocaleChanged when the UI language is changed in the options
        profile.LocaleChanged += (_, _) => UpdateLanguage();
        SettingChanged += Raise;
        Strings.Instance.LanguageChanged += () => Raise(nameof(NinaOpticsText));
        UpdateLanguage();
    }

    /// <summary>Plugin language = N.I.N.A.'s UI language (German if "de", else English).</summary>
    void UpdateLanguage() {
        try {
            Strings.Instance.SetLanguage(_profile.ActiveProfile?.ApplicationSettings?.Language);
        } catch (Exception ex) {
            NINA.Core.Utility.Logger.Warning($"Newton-Kollimation: Sprache nicht lesbar: {ex.Message}");
        }
    }

    /// <summary>UI texts for XAML bindings ({Binding S[key]}).</summary>
    public Strings S => Strings.Instance;

    public event PropertyChangedEventHandler PropertyChanged;
    void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    static void Changed(string name) => SettingChanged?.Invoke(name);
    double D(double def, [CallerMemberName] string n = null) => _acc.GetValueDouble(n, def);
    void SetD(double v, [CallerMemberName] string n = null) { _acc.SetValueDouble(n, v); Changed(n); }
    int I(int def, [CallerMemberName] string n = null) => _acc.GetValueInt32(n, def);
    void SetI(int v, [CallerMemberName] string n = null) { _acc.SetValueInt32(n, v); Changed(n); }
    bool B(bool def, [CallerMemberName] string n = null) => _acc.GetValueBoolean(n, def);
    void SetB(bool v, [CallerMemberName] string n = null) { _acc.SetValueBoolean(n, v); Changed(n); }

    // ---- optics: taken from N.I.N.A. (profile / camera driver), each value can be overridden (0 = N.I.N.A.) ----
    /// <summary>Mirror focal length in mm; 0 = from the NINA profile (divided by the corrector factor).</summary>
    public double FocalLengthOverride { get => D(0); set => SetD(value); }
    /// <summary>Mirror f-ratio; 0 = from the NINA profile.</summary>
    public double FocalRatioOverride { get => D(0); set => SetD(value); }
    /// <summary>Camera pixel size in µm (unbinned); 0 = from the camera driver.</summary>
    public double PixelSizeOverride { get => D(0); set => SetD(value); }
    /// <summary>Focal length factor of reducer / coma corrector (1.0 = none, e.g. 0.95 or 1.15). NINA's profile normally holds the system focal length.</summary>
    public double CorrectorFactor { get => D(1.0); set => SetD(value); }
    /// <summary>For display on the options page.</summary>
    public string NinaOpticsText {
        get {
            var S = Strings.Instance;
            var tel = _profile.ActiveProfile?.TelescopeSettings;
            if (tel == null) return S["noProfile"];
            var c = S.Culture;
            return S.F("ninaOptics", tel.Name,
                tel.FocalLength > 0 ? tel.FocalLength.ToString("0", c) + " mm" : S["notSet"],
                tel.FocalRatio > 0 ? "f/" + tel.FocalRatio.ToString("0.0#", c) : S["notSet"]);
        }
    }

    /// <summary>Values actually used: NINA unless overridden.</summary>
    public OpticsValues ResolveOptics(double cameraPixelUm) {
        var tel = _profile.ActiveProfile.TelescopeSettings;
        return OpticsValues.Resolve(tel.FocalLength, tel.FocalRatio, cameraPixelUm,
            FocalLengthOverride, FocalRatioOverride, PixelSizeOverride, CorrectorFactor);
    }

    // ---- telescope geometry ----
    public double SecondaryMinorAxis { get => D(58); set => SetD(value); }
    /// <summary>Secondary offset in mm; 0 = automatic (minor axis / (4 N)).</summary>
    public double SecondaryOffset { get => D(0); set => SetD(value); }
    /// <summary>Distance secondary centre (tube axis) to the focal plane along the focuser axis, mm.</summary>
    public double SecondaryToFocus { get => D(230); set => SetD(value); }
    public double TubeRadius { get => D(115); set => SetD(value); }
    public double FocuserRadius { get => D(24); set => SetD(value); }
    public bool HasComaCorrector { get => B(true); set => SetB(value); }
    /// <summary>Camera rotation around the focuser axis (deg): sensor x axis vs. telescope y axis.</summary>
    public double CameraRotation { get => D(0); set => SetD(value); }

    // ---- collimation screws ----
    public double PrimaryScrewRadius { get => D(70); set => SetD(value); }
    public double PrimaryScrewPitch { get => D(1.0); set => SetD(value); }
    /// <summary>Azimuth of screw A seen from behind, deg from the focuser direction.</summary>
    public double PrimaryScrewAngleA { get => D(0); set => SetD(value); }
    public bool PrimaryClockwiseMovesForward { get => B(true); set => SetB(value); }
    public double SecondaryScrewRadius { get => D(10); set => SetD(value); }
    public double SecondaryScrewPitch { get => D(0.7); set => SetD(value); }
    public double SecondaryScrewAngle1 { get => D(60); set => SetD(value); }
    public bool SecondaryClockwisePushesDown { get => B(true); set => SetB(value); }

    // ---- measurement ----
    public double DefocusMM { get => D(1.5); set => SetD(value); }
    public double ExposureSeconds { get => D(2); set => SetD(value); }
    /// <summary>Largest binning offered (the camera may allow less: the capture then uses its maximum).</summary>
    public const int MaxBinning = 4;
    /// <summary>Binning of the measurement frames, 1..4. 2×2 is the setting the measurement was studied with in simulation.</summary>
    public int Binning { get => Math.Clamp(I(2), 1, MaxBinning); set { SetI(Math.Clamp(value, 1, MaxBinning)); Changed(nameof(BinningIndex)); } }
    /// <summary>For the options page: 0 = 1×1 … 3 = 4×4.</summary>
    public int BinningIndex { get => Binning - 1; set => Binning = value + 1; }
    /// <summary>0 = automatic two-phase workflow (the plugin drives the focuser: phase 1 alternates intra/extra around the
    /// focus position, phase 2 stays on one side); 1 = manual (the user moves the focuser). Stored under the old key
    /// "FocusPlan" (same meaning for 1; 0 used to alternate forever), so existing profiles keep their choice.</summary>
    public int Workflow { get => _acc.GetValueInt32("FocusPlan", 0); set { _acc.SetValueInt32("FocusPlan", value); Changed(nameof(Workflow)); } }
    /// <summary>Focuser position of best focus (steps); set from the current position when starting.</summary>
    public int FocusZeroPosition { get => I(0); set => SetI(value); }
    /// <summary>Focuser step size (µm of defocus per step) learned from the donut sizes in the last run; 0 = unknown.</summary>
    public double LearnedStepUm { get => D(0); set => SetD(value); }
    /// <summary>Increasing focuser steps move the camera outwards (extrafocal).</summary>
    public bool StepsIncreaseOutwards { get => B(true); set => SetB(value); }
    /// <summary>Without focuser: the defocus the user has set by hand (mm, + = extrafocal).</summary>
    public double ManualDefocusMM { get => D(1.5); set => SetD(value); }
    public double SeeingArcsec { get => D(2.5); set => SetD(value); }
    public double DesignSeeingArcsec { get => D(2); set => SetD(value); }
    public bool ShowFramesInNina { get => B(true); set => SetB(value); }
    public int WindowFrames { get => I(20); set => SetI(value); }

    // ---- remote interface (Touch 'N' Stars, browsers) ----
    public bool ApiEnabled { get => B(true); set => SetB(value); }
    public int ApiPort { get => I(1890); set => SetI(value); }

    /// <summary>Builds the optical model from N.I.N.A. values (or overrides), the camera and these settings.</summary>
    public ScopeConfig ToScope(OpticsValues optics, int bin, int width, int height) {
        double n = optics.FRatio;
        double offset = SecondaryOffset > 0 ? SecondaryOffset : SecondaryMinorAxis / (4 * n);
        return new ScopeConfig {
            Name = _profile.ActiveProfile.TelescopeSettings.Name, D = optics.ApertureMM, F = optics.FocalLengthMM,
            SecMinor = SecondaryMinorAxis, SecOffset = offset, S = SecondaryToFocus,
            TubeRadius = TubeRadius, FocuserRadius = FocuserRadius, Cc = HasComaCorrector, CamRot = CameraRotation,
            Pixel = optics.PixelSizeUm, Bin = bin, Nx = width * bin, Ny = height * bin,
            PrimaryScrews = new Screws(PrimaryScrewRadius, PrimaryScrewPitch, new[] { PrimaryScrewAngleA, PrimaryScrewAngleA + 120, PrimaryScrewAngleA + 240 }, new[] { "A", "B", "C" }),
            SecondaryScrews = new Screws(SecondaryScrewRadius, SecondaryScrewPitch, new[] { SecondaryScrewAngle1, SecondaryScrewAngle1 + 120, SecondaryScrewAngle1 + 240 }, new[] { "1", "2", "3" }),
        };
    }
}
