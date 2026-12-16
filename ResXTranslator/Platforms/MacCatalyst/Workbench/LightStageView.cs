using System.Runtime.InteropServices;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using Metal;
using MetalKit;
using UIKit;

namespace ResXTranslator.Workbench;

/// <summary>
/// The light scene: warm strands from the source, the engine lens, and one cool
/// strand for each request. Each part shows a real state of the workspace.
/// </summary>
/// <remarks>
/// The scene stops when nothing changes. Reduce Motion and Low Power Mode keep
/// the state and stop the travel.
/// </remarks>
sealed class LightStageView : UIView, IMTKViewDelegate
{
    /// <summary>The height of the scene above the string table.</summary>
    public const double BandHeight = 272;
    const double BandLensY = 184;
    const double BandLensRadius = 37;
    const double HeroLensRadius = 60;
    const double QuietDelay = 5;
    const int UniformFloats = 64;
    const int StrandOffset = 24;

    readonly float[] _uniforms = new float[UniformFloats];
    readonly GCHandle _uniformHandle;
    readonly MTKView? _metalView;
    readonly IMTLCommandQueue? _queue;
    readonly IMTLRenderPipelineState? _pipeline;
    readonly StrandState[] _strands = new StrandState[Prism.StrandCount];
    readonly List<NSObject> _observers = [];
    Spring _hero = new(1, 7.5);
    Spring _source = new(0, 3.6);
    Spring _lamp = new(0, 5);
    Spring _target = new(0, 3.4);
    Spring _flow = new(0, 4);
    Spring _limit = new(LlmSettings.MinimumConcurrency, 10);
    Spring _drag = new(0, 9);
    Spring _fail = new(0, 5);
    Spring _spin = new(0, 7);
    Spring _lensX = new(0, 9);
    double _flash;
    double _clock;
    double _clockSpeed = 1;
    double _flowPhase;
    double _rippleAge = 10;
    CGPoint _ripple;
    double _lastFrame;
    double _quietSince;

    public LightStageView()
    {
        _uniformHandle = GCHandle.Alloc(_uniforms, GCHandleType.Pinned);
        BackgroundColor = Prism.Canvas;
        IsAccessibilityElement = false;

        if (MTLDevice.SystemDefault is not { } device ||
            device.CreateCommandQueue() is not { } queue ||
            CreatePipeline(device) is not { } pipeline)
        {
            // Without Metal the app keeps every function on a plain background.
            return;
        }

        _queue = queue;
        _pipeline = pipeline;
        _metalView = new MTKView(CGRect.Empty, device)
        {
            ColorPixelFormat = MTLPixelFormat.BGRA8Unorm,
            PreferredFramesPerSecond = 60,
            Delegate = this,
            UserInteractionEnabled = false
        };

        if (_metalView.Layer is CAMetalLayer layer)
        {
            layer.ColorSpace = CGColorSpace.CreateSrgb();
        }

        AddSubview(_metalView);
        Prism.ObserveAppearance(this, static stage => stage.Wake());
        ObserveActivity();
    }

    static IMTLRenderPipelineState? CreatePipeline(IMTLDevice device)
    {
        using var options = new MTLCompileOptions();
        var library = device.CreateLibrary(LightStageShader.Source, options, out var error);

        if (library is null)
        {
            AppDiagnostics.Write("Workbench", $"The light scene did not compile | {error?.LocalizedDescription}");
            return null;
        }

        using var descriptor = new MTLRenderPipelineDescriptor
        {
            VertexFunction = library.CreateFunction("stageVertex"),
            FragmentFunction = library.CreateFunction("stageFragment")
        };
        descriptor.ColorAttachments[0].PixelFormat = MTLPixelFormat.BGRA8Unorm;
        return device.CreateRenderPipelineState(descriptor, out _);
    }

    /// <summary>
    /// The quiet motion of the scene stops while another window is in front. The
    /// Mac keeps the app active then, so the window state is the useful signal.
    /// </summary>
    bool IsInFront => TraitCollection.ActiveAppearance != UIUserInterfaceActiveAppearance.Inactive;

    void ObserveActivity()
    {
        if (OperatingSystem.IsMacCatalystVersionAtLeast(17))
        {
            this.RegisterForTraitChanges<UITraitActiveAppearance>((_, _) => Wake());
        }

        var center = NSNotificationCenter.DefaultCenter;
        _observers.Add(center.AddObserver(UIApplication.DidBecomeActiveNotification, _ => Wake()));
        _observers.Add(center.AddObserver(UIView.ReduceMotionStatusDidChangeNotification, _ => Wake()));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var observer in _observers)
            {
                observer.Dispose();
            }

            _observers.Clear();

            if (_uniformHandle.IsAllocated)
            {
                _uniformHandle.Free();
            }
        }

        base.Dispose(disposing);
    }

    // ------------------------------------------------------------------- State

    /// <summary>True while the scene fills the window, before a source exists.</summary>
    public bool IsHero
    {
        get => _hero.Target > 0.5;
        set => SetTarget(ref _hero, value ? 1 : 0);
    }

    public bool HasSource
    {
        set => SetTarget(ref _source, value ? 1 : 0);
    }

    public bool IsEngineReady
    {
        set => SetTarget(ref _lamp, value ? 1 : 0);
    }

    public bool HasTarget
    {
        set => SetTarget(ref _target, value ? 1 : 0);
    }

    public bool IsRunning
    {
        set => SetTarget(ref _flow, value ? 1 : 0);
    }

    public bool IsFailed
    {
        set => SetTarget(ref _fail, value ? 1 : 0);
    }

    public bool IsDropTarget
    {
        set => SetTarget(ref _drag, value ? 1 : 0);
    }

    public int RequestLimit
    {
        set => SetTarget(ref _limit, value);
    }

    /// <summary>The horizontal center of the area that the sidebars leave free.</summary>
    public void SetLensCenter(double x, bool animated)
    {
        if (!animated || _lensX.Value == 0)
        {
            _lensX.Value = x;
        }

        SetTarget(ref _lensX, x);
    }

    public CGPoint LensCenter => new(_lensX.Target, LensY(_hero.Target));

    double LensY(double hero) => BandLensY + (HeroLensY - BandLensY) * hero;

    double HeroLensY => Math.Max(190, Bounds.Height * 0.37);

    void SetTarget(ref Spring spring, double target)
    {
        if (spring.Target == target)
        {
            return;
        }

        spring.Target = target;
        Wake();
    }

    /// <summary>Draws the cool strands again for a new target language.</summary>
    public void RedrawTarget()
    {
        _target.Value = 0;
        _target.Target = 1;
        Wake();
    }

    public void SetStrand(int slot, bool isActive, bool isRetry)
    {
        if (slot < 0 || slot >= _strands.Length)
        {
            return;
        }

        _strands[slot].IsActive = isActive;
        _strands[slot].IsRetry = isRetry;
        Wake();
    }

    public void ClearStrands()
    {
        for (var slot = 0; slot < _strands.Length; slot++)
        {
            _strands[slot].IsActive = false;
            _strands[slot].IsRetry = false;
        }

        Wake();
    }

    /// <summary>One quarter turn of the spark for each completed batch.</summary>
    public void Turn() => SetTarget(ref _spin, _spin.Target + Math.PI / 2);

    public void Flash(double strength)
    {
        _flash = Math.Max(_flash, Motion.IsReduced ? strength * 0.4 : strength);
        Wake();
    }

    public void Ripple(CGPoint point)
    {
        if (Motion.IsReduced)
        {
            return;
        }

        _ripple = point;
        _rippleAge = 0;
        Wake();
    }

    public void Wake()
    {
        _quietSince = CAAnimation.CurrentMediaTime();

        if (_metalView is { Paused: true } view)
        {
            _lastFrame = 0;
            view.Paused = false;
        }
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();

        if (_metalView is not null)
        {
            _metalView.Frame = Bounds;
        }

        Wake();
    }

    // ------------------------------------------------------------------- Frame

    void Advance(double seconds)
    {
        var isReduced = Motion.IsReduced;
        _hero.Step(seconds, isReduced);
        _source.Step(seconds, isReduced);
        _lamp.Step(seconds, isReduced);
        _target.Step(seconds, isReduced);
        _flow.Step(seconds, isReduced);
        _limit.Step(seconds, isReduced);
        _drag.Step(seconds, isReduced);
        _fail.Step(seconds, isReduced);
        _lensX.Step(seconds, isReduced);

        if (isReduced)
        {
            _spin.Value = _spin.Target;
        }
        else
        {
            _spin.Step(seconds, false);
        }

        _flash *= Math.Exp(-seconds * 2.1);
        _rippleAge += seconds;

        var blend = 1 - Math.Exp(-seconds * 7);

        for (var slot = 0; slot < _strands.Length; slot++)
        {
            ref var strand = ref _strands[slot];
            strand.Energy += ((strand.IsActive ? 1 : 0) - strand.Energy) * blend;
            strand.Retry += ((strand.IsRetry ? 1 : 0) - strand.Retry) * blend;

            if (!isReduced)
            {
                // A retry travels slowly, because the request waits.
                strand.Pulse += seconds * (0.55 + 0.05 * slot) * (1 - 0.7 * strand.Retry) * _clockSpeed;
            }
        }

        var isResting = isReduced || NSProcessInfo.ProcessInfo.LowPowerModeEnabled || IsQuiet();
        var speed = isResting ? 0 : 1;
        _clockSpeed += (speed - _clockSpeed) * (1 - Math.Exp(-seconds * 2.2));
        _clock += seconds * _clockSpeed;
        _flowPhase += seconds * _clockSpeed * 2.6 * _flow.Value;
    }

    /// <summary>
    /// The empty scene drifts while its window is in front. With a source, the scene
    /// rests a few seconds after the last change. A run always moves.
    /// </summary>
    bool IsQuiet()
    {
        if (_flow.Target > 0)
        {
            return false;
        }

        return !IsInFront ||
            (!IsHero && CAAnimation.CurrentMediaTime() - _quietSince > QuietDelay);
    }

    bool IsSettled =>
        _hero.IsSettled && _source.IsSettled && _lamp.IsSettled && _target.IsSettled && _flow.IsSettled &&
        _limit.IsSettled && _drag.IsSettled && _fail.IsSettled && _spin.IsSettled && _lensX.IsSettled &&
        _flash < 0.004 && _rippleAge > 3 && _clockSpeed < 0.02 &&
        Array.TrueForAll(_strands, strand =>
            Math.Abs(strand.Energy - (strand.IsActive ? 1 : 0)) < 0.01 &&
            Math.Abs(strand.Retry - (strand.IsRetry ? 1 : 0)) < 0.01);

    void WriteUniforms(CGSize size, double scale, bool isDark)
    {
        var hero = _hero.Value;
        var u = _uniforms;
        u[0] = (float)size.Width;
        u[1] = (float)(BandHeight + (size.Height - BandHeight) * hero);
        u[2] = (float)_lensX.Value;
        u[3] = (float)LensY(hero);
        u[4] = (float)_ripple.X;
        u[5] = (float)_ripple.Y;
        u[6] = (float)scale;

        // The clock wraps before the noise in the shader loses precision.
        u[7] = (float)(_clock % 3600);
        u[8] = isDark ? 1 : 0;
        u[9] = (float)_source.Value;
        u[10] = (float)_lamp.Value;
        u[11] = (float)_target.Value;
        u[12] = (float)_flow.Value;
        u[13] = (float)_flash;
        u[14] = (float)_fail.Value;
        u[15] = (float)hero;
        u[16] = (float)(0.07 + 0.72 * Math.Max(0, hero));
        u[17] = (float)_limit.Value;
        u[18] = (float)_rippleAge;
        u[19] = (float)(_spin.Value % (Math.PI * 2));
        u[20] = (float)(BandLensRadius + (HeroLensRadius - BandLensRadius) * hero);
        u[21] = (float)_drag.Value;

        for (var slot = 0; slot < _strands.Length; slot++)
        {
            var offset = StrandOffset + slot * 4;
            u[offset] = (float)_strands[slot].Energy;
            u[offset + 1] = (float)(_strands[slot].Pulse % 1);
            u[offset + 2] = (float)_strands[slot].Retry;
            u[offset + 3] = (float)(_flowPhase % (Math.PI * 2));
        }
    }

    void Encode(IMTLRenderCommandEncoder encoder)
    {
        encoder.SetRenderPipelineState(_pipeline!);
        encoder.SetFragmentBytes(_uniformHandle.AddrOfPinnedObject(), UniformFloats * sizeof(float), 0);
        encoder.DrawPrimitives(MTLPrimitiveType.Triangle, 0, 3);
        encoder.EndEncoding();
    }

    public void DrawableSizeWillChange(MTKView view, CGSize size)
    {
    }

    public void Draw(MTKView view)
    {
        var now = CAAnimation.CurrentMediaTime();
        var seconds = _lastFrame == 0 ? 1d / 60 : Math.Min(0.05, now - _lastFrame);
        _lastFrame = now;
        Advance(seconds);

        if (Bounds.Width < 1 || Bounds.Height < 1)
        {
            return;
        }

        // The layer has only three drawables. Each frame returns its own at once,
        // because the garbage collector can be too late.
        using var commands = _queue!.CommandBuffer();
        using var pass = view.CurrentRenderPassDescriptor;
        using var drawable = view.CurrentDrawable;

        if (commands is null || pass is null || drawable is null)
        {
            return;
        }

        using var encoder = commands.CreateRenderCommandEncoder(pass);
        using var texture = drawable.Texture;

        if (encoder is null)
        {
            return;
        }

        var scale = texture.Width / (double)Bounds.Width;
        WriteUniforms(Bounds.Size, scale, TraitCollection.UserInterfaceStyle == UIUserInterfaceStyle.Dark);

        // The table covers everything below the band, so those pixels need no work.
        if (_hero.IsSettled && !IsHero)
        {
            encoder.SetScissorRect(new MTLScissorRect(
                0,
                0,
                texture.Width,
                Math.Min(texture.Height, (nuint)Math.Ceiling((BandHeight + 2) * scale))));
        }

        Encode(encoder);
        commands.PresentDrawable(drawable);
        commands.Commit();

        var framesPerSecond = IsHero && _hero.IsSettled && _drag.Target == 0 ? 30 : 60;
        if (view.PreferredFramesPerSecond != framesPerSecond)
        {
            view.PreferredFramesPerSecond = framesPerSecond;
        }

        if (IsSettled)
        {
            view.Paused = true;
        }
    }

    struct StrandState
    {
        public bool IsActive;
        public bool IsRetry;
        public double Energy;
        public double Retry;
        public double Pulse;
    }

    /// <summary>A critically damped spring. It keeps its speed when the target changes.</summary>
    struct Spring(double value, double frequency)
    {
        public double Value = value;
        public double Target = value;
        double _velocity;

        public readonly bool IsSettled => Math.Abs(Value - Target) < 0.002 && Math.Abs(_velocity) < 0.01;

        public void Step(double seconds, bool isReduced)
        {
            // Reduce Motion keeps a quick fade between two states.
            var speed = isReduced ? 22 : frequency;
            var offset = Value - Target;
            var momentum = (_velocity + speed * offset) * seconds;
            var decay = Math.Exp(-speed * seconds);
            Value = Target + (offset + momentum) * decay;
            _velocity = (_velocity - speed * momentum) * decay;

            if (IsSettled)
            {
                Value = Target;
                _velocity = 0;
            }
        }
    }
}
