using System.Collections.ObjectModel;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CollimationNewt.Core;
using CollimationNewt.Core.Analysis;
using CollimationNewt.Core.Optics;
using CollimationNewt.Core.Stability;
using CollimationNewt.Plugin.Api;
using NINA.Core.Model;
using NINA.Core.Model.Equipment;
using CommunityToolkit.Mvvm.Input;
using RelayCommand = CommunityToolkit.Mvvm.Input.RelayCommand;
using NINA.Core.Utility;
using NINA.Core.Utility.Notification;
using NINA.Equipment.Interfaces.Mediator;
using NINA.Equipment.Interfaces.ViewModel;
using NINA.Equipment.Model;
using NINA.Plugin.Interfaces;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.WPF.Base.ViewModel;

namespace CollimationNewt.Plugin;

/// <summary>Dock panel "Newton-Kollimation" in NINA's imaging tab. Runs the measurement loop:
/// move focuser (automatic workflow) or read its position (manual) -> capture -> analyse -> show screw advice.
/// The loop runs on the UI context (it is started from the UI thread and awaits without ConfigureAwait); only the
/// analysis runs on the thread pool. Requests from buttons / the HTTP interface set flags that the loop applies
/// between frames, so the session and the workflow are only touched by the loop.</summary>
[Export(typeof(IDockableVM))]
public class CollimationVM : DockableVM {
    readonly ICameraMediator _camera;
    readonly IImagingMediator _imaging;
    readonly IFocuserMediator _focuser;
    readonly ITelescopeMediator _telescope;
    readonly IApplicationStatusMediator _status;
    readonly CollimationApi _api;
    readonly ResultBroadcaster _broadcast = new();
    CancellationTokenSource _cts;
    CollimationSession _session;
    CollimationWorkflow _workflow = new();
    string _scopeKey;
    ScopeConfig _lastScope;
    BitmapSource _lastPreviewSource;
    volatile bool _turnedRequested, _flipRequested, _remeasureRequested, _distanceChanged;
    int _resetNoteFrames;
    Func<string, string> _statusFn = l => Strings.Get(l, "stReady");

    static Strings S => Strings.Instance;

    [ImportingConstructor]
    public CollimationVM(IProfileService profileService, ICameraMediator camera, IImagingMediator imaging,
                         IFocuserMediator focuser, ITelescopeMediator telescope, IApplicationStatusMediator status) : base(profileService) {
        _camera = camera; _imaging = imaging; _focuser = focuser; _telescope = telescope; _status = status;
        Settings = new PluginSettings(profileService);
        Title = S["title"];
        UpdateFlow();
        var g = new GeometryGroup();
        g.Children.Add(Geometry.Parse("M12,2 A10,10 0 1 1 11.99,2 Z M12,7 A5,5 0 1 1 11.99,7 Z M12,0 L12,4 M12,20 L12,24 M0,12 L4,12 M20,12 L24,12"));
        g.Freeze();
        ImageGeometry = g;
        StartCommand = new AsyncRelayCommand(() => Start(), () => !IsRunning);
        StopCommand = new RelayCommand(Stop, () => IsRunning);
        TurnedCommand = new RelayCommand(RequestTurned);
        FlipCommand = new RelayCommand(RequestFlip, () => !AutoActive);
        RemeasureCommand = new RelayCommand(RequestRemeasure);
        ApplyTipCommand = new RelayCommand<TipRow>(t => ApplyTip(t?.Tip));
        _api = new CollimationApi(this);
        ConfigureApi();
        Settings.PropertyChanged += OnSettingChanged;
        S.LanguageChanged += OnLanguageChanged;
        // a focuser connects or disconnects without telling the panel: the banner and the buttons depend on it
        var disp = Application.Current?.Dispatcher;
        if (disp != null) {
            _equipmentTimer = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(2), System.Windows.Threading.DispatcherPriority.Background,
                (_, _) => OnEquipmentTick(), disp);
            _equipmentTimer.Start();
        }
    }

    readonly System.Windows.Threading.DispatcherTimer _equipmentTimer;
    bool _focuserSeen;
    void OnEquipmentTick() => Guarded(() => {
        if (IsRunning) return; // a run keeps the equipment it started with
        bool f = SafeFocuserConnected();
        if (f == _focuserSeen) return;
        _focuserSeen = f;
        (FlipCommand as RelayCommand)?.NotifyCanExecuteChanged();
        UpdateWorkflowTexts();
        UpdateFlow();
    });

    /// <summary>N.I.N.A.'s inter-plugin message broker (optional: null if this N.I.N.A. does not export it).</summary>
    [Import(AllowDefault = true)]
    public IMessageBroker MessageBroker { get => _broadcast.Broker; set => _broadcast.Broker = value; }

    /// <summary>Runs <paramref name="a"/> on the UI thread; exceptions are logged, never passed on (these are
    /// handlers of N.I.N.A.'s own events: an exception there must not reach N.I.N.A.).</summary>
    static void Guarded(Action a) {
        void Run() { try { a(); } catch (Exception ex) { Logger.Error(ex); } }
        try {
            var d = Application.Current?.Dispatcher;
            if (d == null || d.CheckAccess()) Run(); else d.BeginInvoke((Action)Run);
        } catch (Exception ex) { Logger.Error(ex); }
    }

    void OnSettingChanged(object sender, PropertyChangedEventArgs e) {
        // null = profile switched: every value may have changed
        if (e.PropertyName is null or nameof(PluginSettings.DefocusMM)) _distanceChanged = true;
        Guarded(() => {
            if (e.PropertyName is null or nameof(PluginSettings.ApiEnabled) or nameof(PluginSettings.ApiPort)) ConfigureApi();
            if (e.PropertyName is null or nameof(PluginSettings.Workflow)) {
                RaisePropertyChanged(nameof(AutoSelected)); RaisePropertyChanged(nameof(ManualSelected));
                (FlipCommand as RelayCommand)?.NotifyCanExecuteChanged();
                _stopNote = null;
                if (!IsRunning) { UpdateWorkflowTexts(); UpdateFlow(); }
            }
            // the corrector decides whether the side is read from the frames (and the "other side" button shows)
            if (e.PropertyName is nameof(PluginSettings.HasComaCorrector)) UpdateFlow();
        });
    }

    void OnLanguageChanged() => Guarded(() => {
        Title = S["title"];
        UpdateFlow();
        RaisePropertyChanged(nameof(StatusText));
        OpticsText = Optics != null ? OpticsLine(Optics) : S["opticsInit"];
        if (LastResult != null && _lastScope != null) Show(LastResult, _lastPreviewSource, _lastScope);
        else UpdateWorkflowTexts();
    });

    /// <summary>Starts, stops or moves the HTTP interface to match the settings (no N.I.N.A. restart needed).</summary>
    void ConfigureApi() {
        if (!Settings.ApiEnabled) _api.Stop();
        else if (_api.Port != Settings.ApiPort) _api.Start(Settings.ApiPort);
    }

    public PluginSettings Settings { get; }
    /// <summary>UI texts for XAML ({Binding S[key]}).</summary>
    public Strings Texts => S;
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand TurnedCommand { get; }
    public ICommand FlipCommand { get; }
    public ICommand RemeasureCommand { get; }
    public ICommand ApplyTipCommand { get; }

    bool _isRunning; public bool IsRunning { get => _isRunning; private set { _isRunning = value; RaisePropertyChanged(); (StartCommand as AsyncRelayCommand)?.NotifyCanExecuteChanged(); (StopCommand as RelayCommand)?.NotifyCanExecuteChanged(); (FlipCommand as RelayCommand)?.NotifyCanExecuteChanged(); if (!value) _reachedAdjust = false; if (value) { _framesPlus = 0; _framesMinus = 0; } UpdateFlow(); } }

    // ---- step bar: where the user is and what to do now ----
    public ObservableCollection<FlowStepItem> FlowSteps { get; } = new();
    string _flowHint = ""; public string FlowHint { get => _flowHint; private set { _flowHint = value; RaisePropertyChanged(); } }
    bool _reachedAdjust;
    int _framesPlus, _framesMinus;
    /// <summary>Usable frames per focus side before adjusting in the manual workflow (like phase 1 of the automatic one).</summary>
    const int ManualFramesPerSide = 3;
    double _flowProgress; public double FlowProgress { get => _flowProgress; private set { _flowProgress = value; RaisePropertyChanged(); } }
    bool _flowProgressVisible; public bool FlowProgressVisible { get => _flowProgressVisible; private set { _flowProgressVisible = value; RaisePropertyChanged(); } }
    /// <summary>Activity line: frame number and what is happening right now (exposing, moving the focuser, analysing).</summary>
    string _frameLabel = ""; public string FrameLabel { get => _frameLabel; private set { _frameLabel = value; RaisePropertyChanged(); } }
    /// <summary>The user moves the focuser: manual workflow, or automatic without a connected focuser.</summary>
    public bool ManualEffective => IsRunning ? _workflow?.IsAuto != true : !AutoActive;

    // ---- the banner: what to do now. Amber: your turn; grey: hands off, the plugin measures; green: done ----
    static Brush Frozen(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
    static readonly Brush BannerAct = Frozen("#FFB300"), BannerWait = Frozen("#3C4A52"), BannerOk = Frozen("#2E7D32"), InkDark = Frozen("#1B1B1B");
    Brush _bannerBg = BannerAct; public Brush BannerBackground { get => _bannerBg; private set { _bannerBg = value; RaisePropertyChanged(); } }
    Brush _bannerFg = InkDark; public Brush BannerForeground { get => _bannerFg; private set { _bannerFg = value; RaisePropertyChanged(); } }
    /// <summary>The latest frame could not be placed on a focus side (refocusing by hand in progress).</summary>
    bool _sideUnclear;
    /// <summary>A focuser is connected (fixed while running).</summary>
    bool _runHasFocuser;
    bool HasFocuserNow => IsRunning ? _runHasFocuser : SafeFocuserConnected();
    /// <summary>"Other focus side" button: with a focuser in the manual workflow (it moves the focuser), or without one
    /// and without a coma corrector (then the side cannot always be read from the frames). With a corrector the
    /// plugin notices the change of side itself.</summary>
    public bool FlipVisible => ManualEffective && (HasFocuserNow || !Settings.HasComaCorrector);

    /// <summary>Step bar and banner from the run state and the latest result (UI thread).</summary>
    void UpdateFlow(SessionResult r = null) {
        var disp = Application.Current?.Dispatcher;
        if (disp != null && !disp.CheckAccess()) { disp.BeginInvoke((Action)(() => UpdateFlow(r))); return; }
        try {
            r ??= IsRunning ? LastResult : null;
            var lang = S.Lang;
            bool auto = IsRunning ? _workflow?.IsAuto == true : AutoActive;
            bool hasFocuser = HasFocuserNow;
            // without a focuser: with a coma corrector the side is read from the frames, else the button says it
            bool readsSide = !hasFocuser && Settings.HasComaCorrector;
            string dist = Fmt(Math.Abs(Settings.ManualDefocusMM) > 0 ? Math.Abs(Settings.ManualDefocusMM) : Settings.DefocusMM, lang);
            string other = Fmt(-(CurrentFocusMM == 0 ? Settings.ManualDefocusMM : CurrentFocusMM), lang);
            int step, kind; // kind 0: your turn, 1: hands off, 2: done
            string hint; bool done = false;
            bool disturbed = r?.Stability is { Accept: false };
            double progress = -1;
            // manual: like phase 1 of the automatic workflow, a few frames on each side before adjusting
            int a = _framesPlus, b = _framesMinus, cur = CurrentFocusMM < 0 ? -1 : 1;
            int nCur = cur > 0 ? a : b, nOther = cur > 0 ? b : a;
            bool manualMeasuring = !auto && !_reachedAdjust && Math.Min(a, b) < ManualFramesPerSide;
            if (!IsRunning) {
                step = 1; kind = 0; hint = _stopNote != null ? _stopNote(lang) : auto ? S["hintPrepAuto"] : S.F("hintPrepManual", dist);
            } else if (auto && _workflow?.Phase == WorkflowPhase.Measure) {
                step = 2; kind = 1; hint = S["hintMeasureAuto"];
            } else if (!auto && _sideUnclear) {
                // going through focus by hand: frames are skipped until they clearly belong to one side
                step = _reachedAdjust ? 4 : 2; kind = 1; hint = S["hintSideCheck"];
            } else if (manualMeasuring) {
                step = 2;
                progress = (Math.Min(a, ManualFramesPerSide) + Math.Min(b, ManualFramesPerSide)) / (2.0 * ManualFramesPerSide);
                if (nCur >= ManualFramesPerSide && nOther == 0) {
                    kind = 0;
                    hint = hasFocuser ? S.F("hintSwitchFocuser", Fmt(-cur * Math.Max(Math.Abs(CurrentFocusMM), 0.5), lang))
                         : readsSide ? S["hintSwitchRead"] : S["hintSwitchButton"];
                } else {
                    kind = 1;
                    hint = nOther > 0 ? S.F("hintMeasureSecond", Math.Min(nCur, ManualFramesPerSide), ManualFramesPerSide)
                         : S.F("hintMeasureFirst", Math.Min(nCur, ManualFramesPerSide), ManualFramesPerSide);
                }
            } else if (r?.C == null && !_reachedAdjust) {
                step = 2; kind = 1; hint = auto ? S["hintMeasureAuto"] : S["hintMeasureManual"];
            } else {
                _reachedAdjust = true;
                bool ok = PrimaryOk && SecondaryOk && r?.C != null;
                if (disturbed || r?.C == null) { step = 3; kind = 1; hint = S["hintSettling"]; }
                else if (!ok) { step = 3; kind = 0; hint = S["hintAdjust"]; }
                else if (r.MeasMode == "single") {
                    step = 4; kind = auto ? 1 : 0;
                    hint = auto ? S["hintConfirmAuto"] : hasFocuser ? S.F("hintConfirmManual", other)
                         : readsSide ? S["hintConfirmRead"] : S["hintConfirmButton"];
                } else { step = 4; done = true; kind = 2; hint = S["hintDone"]; }
            }
            FlowSteps.Clear();
            for (int i = 1; i <= 4; i++) {
                bool isDone = i < step || (i == step && done);
                FlowSteps.Add(new FlowStepItem { Symbol = isDone ? "✓" : i.ToString(), Label = S["flow" + i], IsCurrent = i == step && !done, IsDone = isDone, IsLast = i == 4 });
            }
            // automatic selected but no focuser: say so where the user has to move it
            if (Settings.Workflow == 0 && !auto && kind == 0 && step != 3) hint = S["noFocuserNote"] + hint;
            FlowHint = hint;
            BannerBackground = kind == 0 ? BannerAct : kind == 1 ? BannerWait : BannerOk;
            BannerForeground = kind == 0 ? InkDark : Brushes.White;
            if (progress >= 0) { FlowProgress = progress; FlowProgressVisible = true; }
            else if (auto && IsRunning && _workflow?.Phase == WorkflowPhase.Measure) { FlowProgress = PhaseProgress; FlowProgressVisible = true; }
            else FlowProgressVisible = false;
            FrameLabel = IsRunning && r != null ? S.F("frameNo", r.FrameNo) : "";
            RaisePropertyChanged(nameof(ManualEffective));
            RaisePropertyChanged(nameof(FlipVisible));
        } catch (Exception ex) { Logger.Error(ex); }
    }
    /// <summary>Status line in the plugin language; <see cref="StatusIn"/> for the HTTP interface.</summary>
    public string StatusText => _statusFn(S.Lang);
    public string StatusIn(string lang) => _statusFn(lang);
    void SetStatus(Func<string, string> f) { _statusFn = f; RaisePropertyChanged(nameof(StatusText)); }
    void SetStatus(string key) => SetStatus(l => Strings.Get(l, key));

    string _modeText = "–"; public string ModeText { get => _modeText; private set { _modeText = value; RaisePropertyChanged(); } }
    string _focusText = "–"; public string FocusText { get => _focusText; private set { _focusText = value; RaisePropertyChanged(); } }
    string _cText = "–"; public string CText { get => _cText; private set { _cText = value; RaisePropertyChanged(); } }
    string _tText = "–"; public string TText { get => _tText; private set { _tText = value; RaisePropertyChanged(); } }
    string _ccText = "–"; public string CcText { get => _ccText; private set { _ccText = value; RaisePropertyChanged(); } }
    string _curvText = "–"; public string CurvText { get => _curvText; private set { _curvText = value; RaisePropertyChanged(); } }
    string _opticsText = Strings.Instance["opticsInit"]; public string OpticsText { get => _opticsText; private set { _opticsText = value; RaisePropertyChanged(); } }
    /// <summary>Optics values used for the current model (for the HTTP interface).</summary>
    public OpticsValues Optics { get; private set; }
    string _primaryErr = ""; public string PrimaryErrText { get => _primaryErr; private set { _primaryErr = value; RaisePropertyChanged(); } }
    string _secondaryErr = ""; public string SecondaryErrText { get => _secondaryErr; private set { _secondaryErr = value; RaisePropertyChanged(); } }
    BitmapSource _preview; public BitmapSource Preview { get => _preview; private set { _preview = value; RaisePropertyChanged(); } }
    PlateModel _pPlate = Presentation.Plate(0, 0, ScopeConfig.Default.PrimaryScrews, null, false, Strings.Instance["plateFocuser"]); public PlateModel PrimaryPlate { get => _pPlate; private set { _pPlate = value; RaisePropertyChanged(); } }
    PlateModel _sPlate = Presentation.Plate(0, 0, ScopeConfig.Default.SecondaryScrews, null, true, Strings.Instance["plateFocuser"]); public PlateModel SecondaryPlate { get => _sPlate; private set { _sPlate = value; RaisePropertyChanged(); } }
    public ObservableCollection<ScrewRow> PrimaryScrews { get; } = new();
    public ObservableCollection<ScrewRow> SecondaryScrews { get; } = new();
    public ObservableCollection<TipRow> Tips { get; } = new();
    /// <summary>Tips that need action (level "warn"), shown in the compact main view.</summary>
    public ObservableCollection<TipRow> WarnTips { get; } = new();

    // ---- verdict per mirror: green check when within tolerance, else the screw turns ----
    string _pVerdict = ""; public string PrimaryVerdict { get => _pVerdict; private set { _pVerdict = value; RaisePropertyChanged(); } }
    string _sVerdict = ""; public string SecondaryVerdict { get => _sVerdict; private set { _sVerdict = value; RaisePropertyChanged(); } }
    Brush _pVerdictBrush = Brushes.Gray; public Brush PrimaryVerdictBrush { get => _pVerdictBrush; private set { _pVerdictBrush = value; RaisePropertyChanged(); } }
    Brush _sVerdictBrush = Brushes.Gray; public Brush SecondaryVerdictBrush { get => _sVerdictBrush; private set { _sVerdictBrush = value; RaisePropertyChanged(); } }
    bool _pOk; public bool PrimaryOk { get => _pOk; private set { _pOk = value; RaisePropertyChanged(); } }
    bool _sOk; public bool SecondaryOk { get => _sOk; private set { _sOk = value; RaisePropertyChanged(); } }

    // ---- shake protection badge ----
    string _stabilityText = ""; public string StabilityText { get => _stabilityText; private set { _stabilityText = value; RaisePropertyChanged(); } }
    Brush _stabilityBrush = Brushes.LightGreen; public Brush StabilityBrush { get => _stabilityBrush; private set { _stabilityBrush = value; RaisePropertyChanged(); } }
    bool _stabilityVisible; public bool StabilityVisible { get => _stabilityVisible; private set { _stabilityVisible = value; RaisePropertyChanged(); } }
    /// <summary>"Movement detected – measurement restarted", shown for a few frames after an automatic restart.</summary>
    public bool RecentReset => _resetNoteFrames > 0;

    // ---- workflow / phases ----
    /// <summary>Workflow setting is "automatic" (for the visibility of the phase indicator and "Neu vermessen").</summary>
    public bool AutoSelected => Settings.Workflow == 0;
    /// <summary>Manual workflow: the user moves the focuser ("other focus side" is offered).</summary>
    public bool ManualSelected => Settings.Workflow != 0;
    /// <summary>The plugin drives the focuser: automatic workflow with a connected focuser.</summary>
    public bool AutoActive {
        get { try { return Settings.Workflow == 0 && SafeFocuserConnected(); } catch (Exception) { return false; } }
    }
    string _phaseText = ""; public string PhaseText { get => _phaseText; private set { _phaseText = value; RaisePropertyChanged(); } }
    string _phaseSubText = ""; public string PhaseSubText { get => _phaseSubText; private set { _phaseSubText = value; RaisePropertyChanged(); } }
    double _phaseProgress; public double PhaseProgress { get => _phaseProgress; private set { _phaseProgress = value; RaisePropertyChanged(); } }
    bool _progressVisible; public bool ProgressVisible { get => _progressVisible; private set { _progressVisible = value; RaisePropertyChanged(); } }
    string _calibratedText = ""; public string CalibratedText { get => _calibratedText; private set { _calibratedText = value; RaisePropertyChanged(); } }
    /// <summary>Workflow snapshot for the HTTP interface (UI thread).</summary>
    public WorkflowStatus WorkflowState { get; private set; }

    /// <summary>Latest result for the HTTP interface.</summary>
    public SessionResult LastResult { get; private set; }
    public double CurrentFocusMM { get; private set; }

    bool SafeFocuserConnected() {
        try { return _focuser.GetInfo()?.Connected == true; } catch (Exception) { return false; }
    }

    /// <summary>"I turned a screw": nothing to restart while no measurement runs.</summary>
    public void RequestTurned() {
        if (!IsRunning) return;
        _turnedRequested = true;
        SetStatus("stResetRequested");
    }
    public void RequestFlip() { _flipRequested = true; }
    public void RequestRemeasure() {
        _remeasureRequested = true;
        if (IsRunning) SetStatus("stRemeasureRequested");
    }

    public void ApplyTip(AdvisorTip tip) {
        if (tip?.Action == null) return;
        // the tip's target carries the side (intra = negative); the setting is the distance. Automatic workflow:
        // restarts phase 1 when in phase 2
        if (tip.Action.DefocusMM is double d) Settings.DefocusMM = Math.Round(Math.Abs(d), 1);
        if (tip.Action.ExpFactor is double ef) Settings.ExposureSeconds = Math.Clamp(Math.Round(Settings.ExposureSeconds * ef, 1), 0.5, 30);
        if (tip.Action.Exposure is double ex) Settings.ExposureSeconds = ex;
        // the automatic workflow drives the focuser itself: "other side" is not offered there
        if (tip.Action.Flip && !AutoActive) RequestFlip();
    }

    public void Stop() => _cts?.Cancel();

    /// <summary>Starts the measurement loop. Never throws: it is awaited by a command and fire-and-forget from the
    /// HTTP interface, and an exception must not reach N.I.N.A.</summary>
    /// <param name="interactive">started with the button: questions may be asked in a dialog. From the HTTP
    /// interface nobody may sit at the N.I.N.A. computer: the start is refused instead.</param>
    public async Task Start(bool interactive = true) {
        if (IsRunning) return;
        _stopNote = null;
        UpdateFlow();
        try {
            if (!await EnsureTracking(interactive)) return;
            await Run();
        } catch (Exception ex) {
            // only reachable for failures before the loop's own error handling (e.g. a driver throwing in GetInfo)
            Logger.Error(ex);
            try {
                Notification.ShowError(S["title"] + ": " + ex.Message);
                IsRunning = false;
                SetStatus("stStopped");
                _api.Publish();
            } catch (Exception ex2) { Logger.Error(ex2); }
        }
    }

    /// <summary>The donuts must stand still: a connected mount that does not track would let them drift through the
    /// frame. Asks to switch tracking on (yes: on and go on, no: do not start). No mount connected: nothing to check.</summary>
    async Task<bool> EnsureTracking(bool interactive) {
        NINA.Equipment.Equipment.MyTelescope.TelescopeInfo t;
        try { t = _telescope?.GetInfo(); } catch (Exception ex) { Logger.Error(ex); return true; }
        if (t == null || !t.Connected || t.TrackingEnabled) return true;
        if (!interactive) {
            SetStatus("stTrackingOff");
            Notification.ShowWarning(S["nTrackingOff"]);
            return false;
        }
        var answer = await Application.Current.Dispatcher.InvokeAsync(() =>
            NINA.Core.MyMessageBox.MyMessageBox.Show(S["trackAsk"], S["trackTitle"], MessageBoxButton.YesNo, MessageBoxResult.Yes));
        if (answer != MessageBoxResult.Yes) { SetStatus("stTrackingOff"); return false; }
        try {
            _telescope.SetTrackingEnabled(true);
            // drivers report the new state with a delay
            for (int i = 0; i < 10 && !_telescope.GetInfo().TrackingEnabled; i++) await Task.Delay(300);
            if (_telescope.GetInfo().TrackingEnabled) return true;
        } catch (Exception ex) { Logger.Error(ex); }
        SetStatus("stTrackingOff");
        Notification.ShowWarning(S["nTrackingFailed"]);
        return false;
    }

    async Task Run() {
        var cam = _camera.GetInfo();
        if (!cam.Connected) { Notification.ShowWarning(S["nCamera"]); return; }
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsRunning = true;
        _api.Publish();
        var foc = _focuser.GetInfo();
        bool hasFocuser = foc.Connected;
        _runHasFocuser = hasFocuser;
        _frameErrors = 0;
        _sideUnclear = false;
        int zero = Settings.FocusZeroPosition;
        if (hasFocuser && (zero == 0 || Settings.Workflow == 0)) {
            zero = foc.Position;
            Settings.FocusZeroPosition = zero;
        }
        // focuser step size: learned from the donut sizes the steps produce (FocusStepCalibrator). Probing starts
        // at half of N.I.N.A.'s autofocus step size; the driver's step size is only the first guess.
        int afStep = 0;
        try { afStep = profileService.ActiveProfile.FocuserSettings.AutoFocusStepSize; } catch (Exception ex) { Logger.Error(ex); }
        double guessUm = foc.StepSize > 0 ? foc.StepSize : DefaultStepUm;
        int probe = afStep > 0 ? Math.Max(1, afStep / 2) : Math.Max(1, (int)Math.Round(500 / guessUm));
        _stepCal = new FocusStepCalibrator(probe, probe * 64, guessUm);
        // step size learned in an earlier run: go straight to ±defocus, the first frame confirms it
        if (Settings.LearnedStepUm > 0) _stepCal.Seed(Settings.LearnedStepUm);
        _probeFailNotified = false; _autoDefocusChanges = 0; _binningClampNotified = false; _mosaicSeen = false;
        bool auto = hasFocuser && Settings.Workflow == 0;
        // distance = the defocus setting; home side = extrafocal (the run starts in focus)
        _workflow = new CollimationWorkflow(auto ? WorkflowMode.Auto : WorkflowMode.Manual);
        _workflow.Start(hasFocuser ? Settings.DefocusMM : Settings.ManualDefocusMM);
        // every run is a new measurement (automatic: phase 1 around the new focus position). Frames of an earlier run
        // may show another collimation state, and the shake protection would compare against them: without this,
        // a manual run after Stop/Start fitted old frames of one side with new ones of the other. The shadow
        // calibration stays: it describes the model error, not the screws.
        _session?.Reset();
        _turnedRequested = false; _remeasureRequested = false; _distanceChanged = false;
        RefreshWorkflowState();
        // the automatic plan moves the focuser away from best focus: put it back when the loop ends,
        // even if the plan was switched to manual meanwhile
        bool restoreFocus = false;
        var progress = new Progress<ApplicationStatus>(s => { try { s.Source = Title; _status.StatusUpdate(s); } catch (Exception ex) { Logger.Error(ex); } });
        try {
            while (!ct.IsCancellationRequested) {
                // ---- workflow requests (applied here, between frames) ----
                auto = hasFocuser && Settings.Workflow == 0;
                var wantMode = auto ? WorkflowMode.Auto : WorkflowMode.Manual;
                if (_workflow.Mode != wantMode) {
                    // deviation from JS (distance = |focuser position|): the distance is the defocus setting,
                    // the side the one the focuser is on now
                    _workflow.SetMode(wantMode, (CurrentFocusMM < 0 ? -1 : 1) * Settings.DefocusMM);
                    _session?.ClearWindow();
                    _distanceChanged = false;
                }
                if (_remeasureRequested) {
                    _remeasureRequested = false;
                    _workflow.Restart(); // same distance, same home side
                    _session?.ClearWindow();
                }
                if (_distanceChanged) {
                    _distanceChanged = false;
                    // automatic workflow: a new distance means a new measurement (phase 1 again, home side kept)
                    if (_workflow.IsAuto && Math.Abs(Math.Max(0.5, Settings.DefocusMM) - _workflow.Distance) > 1e-9) {
                        _workflow.SetDistance(Settings.DefocusMM, _workflow.Home);
                        _session?.ClearWindow();
                    }
                }
                RefreshWorkflowState();

                // ---- focus position for this frame ----
                double focusMM;
                foc = _focuser.GetInfo();
                int dir = Settings.StepsIncreaseOutwards ? 1 : -1;
                int frameOutward = 0; // steps from focus, positive = outwards (extrafocal)
                if (auto) {
                    _flipRequested = false; // not offered in the automatic workflow
                    focusMM = _workflow.NextFocus(_session?.AcceptedFrames(1) ?? 0, _session?.AcceptedFrames(-1) ?? 0, CurrentFocusMM);
                    int side = focusMM < 0 ? -1 : 1;
                    if (!_stepCal.Calibrated && !_stepCal.Failed) {
                        // still finding the donut size: grow the distance until donuts are measurable
                        frameOutward = side * _stepCal.ProbeOffset;
                        focusMM = side * Math.Max(1.0, _stepCal.MMFor(_stepCal.ProbeOffset)); // nominal: only the side matters
                        int steps = _stepCal.ProbeOffset;
                        SetStatus(l => Strings.F(l, "stProbing", steps));
                    } else {
                        frameOutward = _stepCal.StepsFor(focusMM);
                        int target0 = zero + dir * frameOutward;
                        var fmm = focusMM;
                        SetStatus(l => Strings.F(l, "stFocuserTo", Fmt(fmm, l), target0));
                    }
                    restoreFocus = true;
                    await _focuser.MoveFocuser(zero + dir * frameOutward, ct);
                } else if (hasFocuser) {
                    if (_flipRequested) {
                        _flipRequested = false;
                        int mirrored = zero - (foc.Position - zero);
                        SetStatus("stFlipping");
                        await _focuser.MoveFocuser(mirrored, ct);
                        foc = _focuser.GetInfo();
                    }
                    frameOutward = dir * (foc.Position - zero);
                    focusMM = _stepCal.MMFor(frameOutward);
                } else {
                    if (_flipRequested) { _flipRequested = false; Settings.ManualDefocusMM = -Settings.ManualDefocusMM; }
                    focusMM = Settings.ManualDefocusMM;
                }
                CurrentFocusMM = focusMM;
                // "I turned a screw": new window; the shake protection keeps the learnt drift as its start value
                if (_turnedRequested) { _turnedRequested = false; _session?.Restart(); _workflow.Turned(); }

                // ---- capture ----
                // colour sensor: read 1x1 and average the colour blocks here, not in the camera (see SoftwareBinning)
                bool colour = _mosaicSeen || cam.SensorType != NINA.Core.Enum.SensorType.Monochrome;
                short bin = colour ? (short)1 : CaptureBinning(cam);
                int block = colour ? SoftwareBinning.ColourBlock(Settings.Binning) : 1;
                double expS = Settings.ExposureSeconds;
                var seq = new CaptureSequence(expS, CaptureSequence.ImageTypes.SNAPSHOT, null, new BinningMode(bin, bin), 1);
                var fNow = focusMM;
                SetStatus(l => Strings.F(l, "stExposing", expS.ToString("0.#", Strings.CultureOf(l)), Fmt(fNow, l)));
                double captureS = _clock.Elapsed.TotalSeconds;
                var exposure = await _imaging.CaptureImage(seq, ct, progress, "Kollimation");
                var image = await exposure.ToImageData(progress, ct);
                if (Settings.ShowFramesInNina) ShowInNina(image, ct);
                if (image.Properties.IsBayered && !colour) {
                    // a colour mosaic from a camera that reports a mono sensor (N.I.N.A.'s File Camera does):
                    // read 1x1 from now on; a binned frame may hold a binned mosaic and is skipped
                    _mosaicSeen = true;
                    Logger.Info("Newton-Kollimation: the camera reports a mono sensor but delivers a colour mosaic; reading 1x1 from now on");
                    if (bin > 1) continue;
                    colour = true;
                    block = SoftwareBinning.ColourBlock(Settings.Binning);
                }
                int rawW = image.Properties.Width, rawH = image.Properties.Height;
                var raw = image.Data.FlatArray;
                // off the UI thread; the buffer is reused: frames are processed strictly one after another
                _frameBuf = await Task.Run(() => colour
                    ? SoftwareBinning.BlockMean(raw, rawW, rawH, block, _frameBuf)
                    : ToFloat(raw, _frameBuf), ct);
                int w = rawW / block, h = rawH / block;
                var data = _frameBuf;
                _captureBin = bin * block;
                _colourSensor = colour;

                // ---- optical model for this camera / binning ----
                var optics = Settings.ResolveOptics(cam.PixelSize);
                var scope = Settings.ToScope(optics, _captureBin, w, h);
                var key = ModelKey(scope);
                Optics = optics;
                OpticsText = OpticsLine(optics);
                if (_session == null || key != _scopeKey) {
                    if (optics.UsesDefaults) Notification.ShowWarning(S["nDefaults"]);
                    SetStatus("stModel");
                    bool rebuilt = _session != null;
                    // a new session also drops the shadow calibration (the model changed)
                    _session = await Task.Run(() => new CollimationSession(scope), ct);
                    _scopeKey = key;
                    // deviation from the JS demo: without a calibration phase 2 would fall back to the bare model,
                    // so the automatic workflow measures both sides again
                    if (rebuilt && _workflow.IsAuto) _workflow.Restart();
                }
                _session.Window = _workflow.Window = Settings.WindowFrames;
                _session.KeepSides = _workflow.KeepSides;
                _session.SeeingFwhmArcsec = Settings.SeeingArcsec;
                _session.DesignSeeingArcsec = Settings.DesignSeeingArcsec;
                _session.Lang = S.Lang;
                // without a focuser the user moves through focus by hand: the frames themselves tell the side
                _session.ReadSide = !hasFocuser;

                // ---- analyse ----
                SetStatus("stAnalysing");
                var session = _session;
                int? calSide = _workflow.CalibrationSide;
                SessionResult res;
                try {
                    res = await Task.Run(() => session.AddFrame(data, w, h, focusMM, expS, calSide, captureS), ct);
                    _frameErrors = 0;
                } catch (Exception ex) when (ex is not OperationCanceledException) {
                    // one bad frame must not end the measurement; the same error on every frame does
                    Logger.Error(ex);
                    if (++_frameErrors >= MaxFrameErrors) throw;
                    SetStatus("stFrameError");
                    continue;
                }
                LogFrame(res, focusMM);
                if (res.SideChanged && !hasFocuser) {
                    // the user went through focus: this is the side from now on (what the "other side" button did)
                    focusMM = res.Focus;
                    Settings.ManualDefocusMM = focusMM;
                    CurrentFocusMM = focusMM;
                }
                _sideUnclear = res.SideUnclear;
                if (res.SidesSwapped) {
                    // every frame so far was on the other side than assumed; the session has turned them round
                    Logger.Info($"Newton-Kollimation: focus sides swapped (focus sign {res.FocusSign}, focuser {hasFocuser})");
                    if (hasFocuser) Notification.ShowWarning(S["nSidesSwappedFocuser"]);
                    else Notification.ShowInformation(S["nSidesSwappedManual"]);
                }
                _workflow.Update(res, session.AcceptedFrames(1), session.AcceptedFrames(-1), focusMM);
                if (_workflow.Forget is double oldSide) session.Stability.Forget(oldSide);
                if (hasFocuser && frameOutward != 0) await LearnStepSize(frameOutward, res, scope, session.PixMM);
                if (auto) await AdjustDefocus(res);
                if (res.Stability?.Reset == true) _resetNoteFrames = 3; else if (_resetNoteFrames > 0) _resetNoteFrames--;
                WorkflowState = _workflow.Status(res.Calibrated, res.CalErr);
                BitmapSource preview = null;
                try { preview = await Task.Run(() => Presentation.Preview(data, w, h, res, session.PixMM), ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { Logger.Error(ex); } // keep the last preview
                LastResult = res;
                int nPlus = session.AcceptedFrames(1), nMinus = session.AcceptedFrames(-1);
                // Show fills ObservableCollections: must run on the dispatcher whatever context the loop resumed on
                await Application.Current.Dispatcher.InvokeAsync(() => {
                    _framesPlus = nPlus; _framesMinus = nMinus;
                    Show(res, preview, scope);
                    _api.Publish();
                    _broadcast.Publish(res, WorkflowState, IsRunning, CurrentFocusMM);
                });
                if (_workflow.Failure is string why) {
                    // phase 1 does not get anywhere: stop instead of moving the focuser on and on, and say why
                    int frames = _workflow.Frames, dropped = _workflow.Dropped, donuts = _workflow.MedianDonuts;
                    _stopNote = l => why == "shake" ? Strings.F(l, "failShake", frames, dropped) : Strings.F(l, "failDonuts", frames, donuts);
                    Logger.Warning($"Newton-Kollimation: phase 1 stopped ({why}) after {frames} frames, {dropped} dropped, {donuts} donuts per frame (median)");
                    Notification.ShowWarning(S["title"] + ": " + _stopNote(S.Lang));
                    break;
                }
            }
        } catch (OperationCanceledException) {
        } catch (Exception ex) {
            Logger.Error(ex);
            Notification.ShowError(S["title"] + ": " + ex.Message);
        } finally {
            if (restoreFocus) {
                SetStatus("stReturning");
                try { await _focuser.MoveFocuser(zero, CancellationToken.None); CurrentFocusMM = 0; } catch (Exception ex) { Logger.Error(ex); }
            }
            // no frames until the next start: hand the frame-sized working memory back (before a new start is possible)
            _session?.ReleaseBuffers();
            _frameBuf = null;
            IsRunning = false;
            if (_stopNote != null) SetStatus(_stopNote); else SetStatus("stStopped");
            try { _status.StatusUpdate(new ApplicationStatus { Source = Title, Status = "" }); } catch (Exception ex) { Logger.Error(ex); }
            _api.Publish();
        }
    }

    /// <summary>Learn the focuser step size from the measured donut size and remember it for the next run (per profile).</summary>
    async Task LearnStepSize(int frameOutward, SessionResult res, ScopeConfig scope, double pixMM) {
        _stepCal.Observe(frameOutward, FocusStepCalibrator.DefocusFromRadius(res.Stats?.MedR ?? double.NaN, scope.F / scope.D, pixMM));
        // only once measured frames back it up
        if (_stepCal.Confirmed && Math.Abs(_stepCal.StepUm - Settings.LearnedStepUm) > 0.02 * _stepCal.StepUm) {
            double learned = Math.Round(_stepCal.StepUm, 4);
            await Application.Current.Dispatcher.InvokeAsync(() => Settings.LearnedStepUm = learned);
        }
        if (_stepCal.Failed && !_probeFailNotified) { _probeFailNotified = true; Notification.ShowWarning(S["nProbeFailed"]); }
    }

    /// <summary>Automatic workflow: the plugin fixes the donut size itself (assistant's defocus advice, phase 1 only, at
    /// most twice per run so that it cannot oscillate).</summary>
    async Task AdjustDefocus(SessionResult res) {
        if (!_stepCal.Calibrated || _workflow.Phase != WorkflowPhase.Measure || _autoDefocusChanges >= 2) return;
        var tip = res.TipsFor("en").FirstOrDefault(t => t.Id is "focus.tooSmall" or "focus.overlap" or "focus.tooLarge" && t.Action?.DefocusMM is double);
        if (tip?.Action?.DefocusMM is not double suggested) return;
        double d = Math.Round(Math.Abs(suggested), 1);
        if (d < 0.5 || Math.Abs(d - Settings.DefocusMM) <= 0.2 * Settings.DefocusMM) return;
        _autoDefocusChanges++;
        await Application.Current.Dispatcher.InvokeAsync(() => Settings.DefocusMM = d);
    }

    float[] _frameBuf;
    int _frameErrors;
    /// <summary>Why the plugin stopped the last run by itself (text per language); null: it did not.</summary>
    Func<string, string> _stopNote;
    /// <summary>Steady clock for the frame times (the shake protection's drift limit needs the real frame interval).</summary>
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    const int MaxFrameErrors = 5;

    /// <summary>Camera pixels (ushort) as float, vectorized; reuses <paramref name="reuse"/> when it has the size.</summary>
    static float[] ToFloat(ushort[] raw, float[] reuse) {
        var dst = reuse?.Length == raw.Length ? reuse : GC.AllocateUninitializedArray<float>(raw.Length);
        int i = 0;
        if (System.Numerics.Vector.IsHardwareAccelerated) {
            var s = System.Runtime.InteropServices.MemoryMarshal.Cast<ushort, System.Numerics.Vector<ushort>>(raw.AsSpan());
            var d = System.Runtime.InteropServices.MemoryMarshal.Cast<float, System.Numerics.Vector<float>>(dst.AsSpan());
            for (int k = 0; k < s.Length; k++) {
                System.Numerics.Vector.Widen(s[k], out System.Numerics.Vector<uint> lo, out System.Numerics.Vector<uint> hi);
                d[2 * k] = System.Numerics.Vector.ConvertToSingle(System.Numerics.Vector.AsVectorInt32(lo)); // <= 65535: exact
                d[2 * k + 1] = System.Numerics.Vector.ConvertToSingle(System.Numerics.Vector.AsVectorInt32(hi));
            }
            i = s.Length * System.Numerics.Vector<ushort>.Count;
        }
        for (; i < raw.Length; i++) dst[i] = raw[i];
        return dst;
    }

    /// <summary>Fallback focuser step size (µm) for drivers that do not report one.</summary>
    const double DefaultStepUm = 1;
    FocusStepCalibrator _stepCal = new(1, 64, DefaultStepUm);
    bool _probeFailNotified;
    bool _binningClampNotified;
    /// <summary>Binning the analysis works with for the latest frame: camera binning × software block (optical model, optics line, log).</summary>
    int _captureBin = 1;
    /// <summary>The latest frame came from a colour sensor and was averaged in software.</summary>
    bool _colourSensor;
    /// <summary>This run got a colour mosaic although the camera reports a mono sensor.</summary>
    bool _mosaicSeen;

    /// <summary>The binning from the options, or the largest square binning below it that the camera offers
    /// (a camera without a list of modes gets the setting as it is).</summary>
    short CaptureBinning(NINA.Equipment.Equipment.MyCamera.CameraInfo cam) {
        int want = Settings.Binning, use = want;
        var offered = cam.BinningModes?.Where(m => m.X == m.Y).Select(m => (int)m.X).ToList();
        if (offered is { Count: > 0 } && !offered.Contains(want)) {
            use = offered.Where(b => b < want).DefaultIfEmpty(offered.Min()).Max();
            if (!_binningClampNotified) {
                _binningClampNotified = true;
                Logger.Warning($"Newton-Kollimation: Kamera bietet kein {want}x{want}-Binning, gemessen wird mit {use}x{use}");
                Notification.ShowWarning(S.F("nBinningClamped", want, use));
            }
        }
        return (short)use;
    }

    /// <summary>The optics line: model values and the binning the analysis works with.</summary>
    string OpticsLine(OpticsValues o) => S.F(_colourSensor ? "opticsColour" : "optics", o.Describe(S.Lang), _captureBin);

    /// <summary>One log line per frame: what the analysis found and what the shake protection decided,
    /// so that a user's N.I.N.A. log shows why frames were dropped.</summary>
    void LogFrame(SessionResult r, double focusMM) {
        var st = r.Stats;
        var sb = r.Stability;
        string why = sb?.Reason switch {
            null => "",
            "shift" => sb.ShiftArcsec is double d ? FormattableString.Invariant($" (shift {d:0.0}\")") : " (star field not found again)",
            var reason => $" ({reason})",
        };
        Logger.Info(FormattableString.Invariant(
            $"Newton-Kollimation: frame {r.FrameNo}, focus {focusMM:0.00} mm, binning {_captureBin}x{_captureBin}{(_colourSensor ? " (colour sensor, averaged from 1x1)" : "")}: stars {st?.Blobs}, donuts {st?.Used}, saturated {st?.Saturated}, R {st?.MedR:0.0} px, edge smear {st?.EdgeSmear:0.00} px; {sb?.State ?? "no shake check"}{why}, window {r.WindowFrames}"));
    }
    int _autoDefocusChanges;

    /// <summary>Hands the frame to N.I.N.A.'s image view (fire and forget, failures only logged).</summary>
    void ShowInNina(NINA.Image.Interfaces.IImageData image, CancellationToken ct) =>
        _imaging.PrepareImage(image, new PrepareImageParameters(true, false), ct).ContinueWith(
            t => Logger.Warning($"Newton-Kollimation: Bild nicht an N.I.N.A. übergeben: {t.Exception?.GetBaseException().Message}"),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    /// <summary>Everything the optical model depends on: a change rebuilds the session (optical model, a few ms).</summary>
    static string ModelKey(ScopeConfig s) {
        static string Screw(Screws x) => FormattableString.Invariant($"{x.Radius}/{x.Pitch}/{string.Join(";", x.Angles.Select(a => a.ToString(CultureInfo.InvariantCulture)))}");
        return FormattableString.Invariant(
            $"{s.F}|{s.D}|{s.Pixel}|{s.Bin}|{s.Nx}x{s.Ny}|{s.SecMinor}|{s.SecOffset}|{s.S}|{s.TubeRadius}|{s.FocuserRadius}|{s.Cc}|{s.CamRot}|{Screw(s.PrimaryScrews)}|{Screw(s.SecondaryScrews)}");
    }

    static string Fmt(double mm, string lang) => (mm > 0 ? "+" : mm < 0 ? "−" : "±") + Math.Abs(mm).ToString("0.00", Strings.CultureOf(lang)) + " mm";

    /// <summary>Workflow snapshot from the workflow and the session's calibration (between frames, UI thread).</summary>
    void RefreshWorkflowState() {
        var cal = _session?.Calibration;
        WorkflowState = _workflow.Status(cal != null, cal?.Err);
        UpdateWorkflowTexts();
    }

    /// <summary>Phase indicator, progress and calibration note (UI thread).</summary>
    void UpdateWorkflowTexts() {
        var wf = IsRunning ? WorkflowState : null;
        var c = S.Culture;
        if (!AutoSelected) {
            PhaseText = S["phManual"]; PhaseSubText = S["phManualSub"]; ProgressVisible = false;
        } else if (IsRunning && !_workflow.IsAuto) {
            PhaseText = S["phManual"]; PhaseSubText = S["phNoFocuser"]; ProgressVisible = false;
        } else if (wf == null || wf.Phase == WorkflowPhase.Measure) {
            int done = wf?.Done ?? 0, total = wf?.Total ?? 2 * _workflow.Options.MinPerSide;
            PhaseText = S.F("phMeasure", done, total); PhaseSubText = S["phMeasureSub"];
            PhaseProgress = total > 0 ? Math.Min(1, done / (double)total) : 0; ProgressVisible = true;
        } else {
            PhaseText = S["phAdjust"];
            PhaseSubText = wf.Refining ? S["phRefining"] : S.F("phAdjustSub", Fmt(wf.Home * wf.Distance, S.Lang));
            PhaseProgress = 1; ProgressVisible = false;
        }
        CalibratedText = wf is { Calibrated: true } && _workflow.IsAuto ? S.F("phCalibrated", (wf.CalErr ?? 0).ToString("0.00", c)) : "";
        RaisePropertyChanged(nameof(RecentReset));
        RaisePropertyChanged(nameof(AutoSelected));
        RaisePropertyChanged(nameof(ManualSelected));
    }

    void ShowStability(StabilityResult s) {
        if (s == null) { StabilityVisible = false; return; }
        var c = S.Culture;
        StabilityVisible = true;
        if (s.State == StabilityState.Disturbed) {
            var detail = s.Reason == "shift" ? (s.ShiftArcsec is double d ? S.F("stShift", d.ToString("0.0", c)) : S["stLost"])
                : s.Reason == "smear" ? S["stSmear"] : "";
            StabilityText = S["stDisturbed"] + (detail.Length > 0 ? $" ({detail})" : "");
            StabilityBrush = Brushes.Coral;
        } else if (s.State == StabilityState.Settling) {
            StabilityText = S.F("stSettling", s.Settled, s.Needed);
            StabilityBrush = Brushes.SkyBlue;
        } else {
            StabilityText = S["stStable"];
            StabilityBrush = Brushes.LightGreen;
        }
    }

    void Show(SessionResult r, BitmapSource preview, ScopeConfig scope) {
        var lang = S.Lang; var c = S.Culture;
        _lastScope = scope; _lastPreviewSource = preview;
        if (preview != null) Preview = preview;
        bool inFocus = Math.Abs(r.Focus) < CollimationSession.NearFocusMM;
        double phys = r.Focus * r.FocusSign; // the session may have found the given sides swapped
        FocusText = $"{Fmt(phys, lang)} " + (inFocus ? S["inFocus"] : phys > 0 ? S["extrafocal"] : S["intrafocal"]) +
                    (r.FocusMeasured is double fm && !inFocus ? S.F("fromDonuts", Fmt(fm * r.FocusSign, lang)) : "");
        ModeText = r.MeasMode switch {
            "both" => S["modeBoth"],
            "two" => S["modeTwo"],
            "single" => S.F(r.CalibrationUsed ? "modeSingleCal" : "modeSingle", r.SysC.ToString("0.00", c)),
            _ => S["modeCollecting"],
        } + S.F("frames", r.WindowFrames);
        double Len(double[] v) => v == null ? double.NaN : Math.Sqrt(v[0] * v[0] + v[1] * v[1]);
        CText = r.C == null ? "–" : $"{Len(r.C).ToString("0.00", c)} mm" + (Len(r.C) < r.TolC ? " ✓" : "") + $" ({S.F("tolerance", r.TolC.ToString("0.00", c))})";
        TText = r.T == null ? "–" : $"{(Len(r.T) * 1e3).ToString("0.00", c)} mrad" + (Len(r.T) < r.TolT ? " ✓" : "") + $" ({S.F("tolerance", (r.TolT * 1e3).ToString("0.0", c))})";
        CcText = r.CcComa is double cc
            ? (Math.Abs(cc) < Math.Max(0.01, 2 * (r.CcComaErr ?? 0)) ? "≈ 0 % ✓" : $"{(cc > 0 ? "+" : "−")}{Math.Abs(cc * 100).ToString("0", c)} % {(cc > 0 ? S["ccUnder"] : S["ccOver"])}")
            : (scope.Cc ? "–" : S["ccNone"]);
        CurvText = r.C == null ? "–" : S.F("corner", $"{(r.CornerDefocusMM >= 0 ? "+" : "−")}{Math.Abs(r.CornerDefocusMM * 1000).ToString("0", c)}");
        PrimaryScrews.Clear(); SecondaryScrews.Clear();
        if (r.Advice != null) {
            foreach (var s in Presentation.ScrewRows(r.Advice.Primary, Settings.PrimaryClockwiseMovesForward, lang)) PrimaryScrews.Add(s);
            // secondary push screws: clockwise pushes the holder down (towards the primary)
            foreach (var s in Presentation.ScrewRows(r.Advice.Secondary, !Settings.SecondaryClockwisePushesDown, lang)) SecondaryScrews.Add(s);
            var e = r.Estimate;
            double px = e.Est["pTiltX"], py = e.Est["pTiltY"], sx = e.Est["sTiltX"], sy = e.Est["sTiltY"];
            PrimaryPlate = Presentation.Plate(px, py, scope.PrimaryScrews, r.Advice.Primary, false, S["plateFocuser"]);
            SecondaryPlate = Presentation.Plate(sx, sy, scope.SecondaryScrews, r.Advice.Secondary, true, S["plateFocuser"]);
            PrimaryErrText = S.F("tiltErr", (Math.Sqrt(px * px + py * py) * 1e3).ToString("0.00", c));
            SecondaryErrText = S.F("tiltErr", (Math.Sqrt(sx * sx + sy * sy) * 1e3).ToString("0.00", c));
        } else {
            // no fit (yet): keep the plates untilted with the configured screws and the focuser marker
            PrimaryPlate = Presentation.Plate(0, 0, scope.PrimaryScrews, null, false, S["plateFocuser"]);
            SecondaryPlate = Presentation.Plate(0, 0, scope.SecondaryScrews, null, true, S["plateFocuser"]);
            PrimaryErrText = ""; SecondaryErrText = "";
        }
        Tips.Clear(); WarnTips.Clear();
        bool flipAllowed = !AutoActive;
        foreach (var t in r.TipsFor(lang)) {
            var row = new TipRow { Area = Strings.Get(lang, "area." + t.Area), Level = t.Level, Text = t.Text, Tip = t, ActionLabel = Presentation.ActionLabel(t, lang, flipAllowed) };
            Tips.Add(row);
            if (t.Level == "warn") WarnTips.Add(row);
        }
        // verdicts: what someone at the screws needs: turns, or the green check
        bool hasC = r.C != null, hasT = r.T != null;
        PrimaryOk = hasC && Len(r.C) <= r.TolC;
        SecondaryOk = hasT && Len(r.T) <= r.TolT;
        // out of tolerance: the value and how far beyond the tolerance it is (the screw list below says what to do)
        PrimaryVerdict = !hasC ? S["verdictWait"] : PrimaryOk ? S["verdictOk"]
            : S.F("verdictOver", Len(r.C).ToString("0.00", c) + " mm", (Len(r.C) / r.TolC).ToString("0.0", c));
        SecondaryVerdict = !hasT ? S["verdictWait"] : SecondaryOk ? S["verdictOk"]
            : S.F("verdictOver", (Len(r.T) * 1e3).ToString("0.00", c) + " mrad", (Len(r.T) / r.TolT).ToString("0.0", c));
        PrimaryVerdictBrush = !hasC ? Brushes.Gray : PrimaryOk ? Brushes.LightGreen : Brushes.Coral;
        SecondaryVerdictBrush = !hasT ? Brushes.Gray : SecondaryOk ? Brushes.LightGreen : Brushes.Coral;
        UpdateFlow(r);
        ShowStability(r.Stability);
        UpdateWorkflowTexts();
        if (IsRunning) {
            if (r.Stability is { Accept: false }) SetStatus("stDiscarded");
            else if (r.C == null) SetStatus("stCollecting");
            else if (_workflow.IsAuto) SetStatus(_workflow.Phase == WorkflowPhase.Measure ? "stRunningMeasure" : _workflow.Refining ? "stRunningRefining" : "stRunningAdjust");
            else SetStatus("stRunning");
        }
    }
}
