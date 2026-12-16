using CoreAnimation;
using CoreGraphics;
using Foundation;
using UIKit;

namespace ResXTranslator.Workbench;

/// <summary>A control that lights up under the pointer and gives a little when pressed.</summary>
abstract class HoverControl : UIControl
{
    readonly UIView _highlight = new()
    {
        BackgroundColor = UIColor.SecondarySystemFill,
        Alpha = 0,
        UserInteractionEnabled = false
    };

    protected HoverControl(nfloat cornerRadius, nfloat restingAlpha = default, UIColor? fill = null)
    {
        RestingAlpha = restingAlpha;
        _highlight.Alpha = restingAlpha;

        if (fill is not null)
        {
            _highlight.BackgroundColor = fill;
        }

        Prism.SetCornerRadius(_highlight, cornerRadius);
        AddSubview(_highlight);
        AddGestureRecognizer(new UIHoverGestureRecognizer(OnHover));
        IsAccessibilityElement = true;
        AccessibilityTraits = UIAccessibilityTrait.Button;
    }

    nfloat RestingAlpha { get; }

    /// <summary>Sends every click to the control, not to a view that decorates it.</summary>
    public override UIView? HitTest(CGPoint point, UIEvent? uiEvent) =>
        base.HitTest(point, uiEvent) is null ? null : this;

    void OnHover(UIHoverGestureRecognizer gesture)
    {
        var isInside = Enabled &&
            gesture.State is UIGestureRecognizerState.Began or UIGestureRecognizerState.Changed;
        var alpha = isInside ? 1 : RestingAlpha;

        if (_highlight.Alpha != alpha)
        {
            Motion.Fade(() => _highlight.Alpha = alpha);
        }
    }

    public override bool Highlighted
    {
        get => base.Highlighted;
        set
        {
            if (base.Highlighted != value)
            {
                base.Highlighted = value;
                Motion.Press(this, value);
            }
        }
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        _highlight.Frame = Bounds;
    }
}

/// <summary>
/// A text field with its own fill and focus ring. The system text field paints a
/// second background on the Mac, and the system search field uses glass. Glass
/// does not belong in the content layer.
/// </summary>
sealed class WellField : UIView
{
    const double HorizontalInset = 11;
    const double SymbolWidth = 22;
    readonly UIView _ring = new() { Alpha = 0, UserInteractionEnabled = false };
    readonly UIImageView? _symbol;

    public WellField(string placeholder, UIColor fill, nfloat fontSize, nfloat cornerRadius, string? symbol = null)
    {
        Input = new UITextField
        {
            Placeholder = placeholder,
            Font = UIFont.SystemFontOfSize(fontSize),
            BackgroundColor = UIColor.Clear,
            BorderStyle = UITextBorderStyle.None
        };
        BackgroundColor = fill;
        Prism.SetCornerRadius(this, cornerRadius);
        Prism.SetCornerRadius(_ring, cornerRadius);
        _ring.Layer.BorderWidth = 1.5f;
        AddSubviews(Input, _ring);

        if (symbol is not null)
        {
            _symbol = new UIImageView(Prism.Symbol(symbol, fontSize)!)
            {
                TintColor = UIColor.SecondaryLabel,
                ContentMode = UIViewContentMode.Left
            };
            AddSubview(_symbol);
        }

        Input.EditingDidBegin += (_, _) => Motion.Fade(() => _ring.Alpha = 1);
        Input.EditingDidEnd += (_, _) => Motion.Fade(() => _ring.Alpha = 0);
        Prism.ObserveAppearance(this, static field => field.ColorRing());
        ColorRing();
    }

    public UITextField Input { get; }

    void ColorRing() =>
        _ring.Layer.BorderColor = Prism.IndigoText.GetResolvedColor(TraitCollection).CGColor;

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        var symbol = _symbol is null ? 0 : SymbolWidth;
        Input.Frame = new CGRect(
            HorizontalInset + symbol,
            0,
            Math.Max(0, Bounds.Width - HorizontalInset * 2 - symbol),
            Bounds.Height);

        if (_symbol is not null)
        {
            _symbol.Frame = new CGRect(HorizontalInset, 0, SymbolWidth, Bounds.Height);
        }

        _ring.Frame = Bounds;
    }
}

/// <summary>A large name on the light scene. It opens the choice behind that name.</summary>
sealed class SlabButton : HoverControl
{
    const double HorizontalInset = 12;
    readonly UILabel _title = Prism.CreateLabel(27, UIFontWeight.Semibold, UIColor.Label);
    readonly UILabel _subtitle = Prism.CreateLabel(12.5f, UIFontWeight.Regular, UIColor.SecondaryLabel);
    readonly UIView _content = new() { UserInteractionEnabled = false };
    readonly bool _isTrailing;

    public SlabButton(bool isTrailing)
        : base(14)
    {
        _isTrailing = isTrailing;
        _title.TextAlignment = isTrailing ? UITextAlignment.Right : UITextAlignment.Left;
        _subtitle.TextAlignment = _title.TextAlignment;
        _title.LineBreakMode = UILineBreakMode.MiddleTruncation;
        _content.AddSubviews(_title, _subtitle);
        AddSubview(_content);
    }

    public void SetText(string title, string subtitle, string accessibilityLabel)
    {
        var isNewTitle = _title.Text != title;
        _title.Text = title;
        _subtitle.Text = subtitle;
        AccessibilityLabel = accessibilityLabel;
        AccessibilityValue = $"{title}, {subtitle}";

        if (isNewTitle && Window is not null)
        {
            LayoutIfNeeded();
            Motion.Reveal(_content, duration: 0.7);
            Motion.SettleColor(_title, _isTrailing ? Prism.FreshText : Prism.Coral, UIColor.Label);
        }
    }

    public override CGSize SizeThatFits(CGSize size)
    {
        var title = _title.SizeThatFits(size);
        var subtitle = _subtitle.SizeThatFits(size);
        var width = Math.Max(title.Width, subtitle.Width) + HorizontalInset * 2;
        return new CGSize(Math.Min(Math.Ceiling(width), size.Width), 66);
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        _content.Bounds = new CGRect(0, 0, Bounds.Width - HorizontalInset * 2, Bounds.Height);
        _content.Center = new CGPoint(Bounds.Width / 2, Bounds.Height / 2);
        _title.Frame = new CGRect(0, 7, _content.Bounds.Width, 34);
        _subtitle.Frame = new CGRect(0, 42, _content.Bounds.Width, 17);
    }
}

/// <summary>
/// The request limit as light. Each lit bar is one strand on the cool side of
/// the scene.
/// </summary>
sealed class StrandSlider : UIControl
{
    const double Gap = 5;
    readonly UIView[] _bars = new UIView[Prism.StrandCount];
    int _value = LlmSettings.MinimumConcurrency;

    public StrandSlider()
    {
        for (var index = 0; index < _bars.Length; index++)
        {
            _bars[index] = new UIView { UserInteractionEnabled = false };
            Prism.SetCornerRadius(_bars[index], 5);
            AddSubview(_bars[index]);
        }

        IsAccessibilityElement = true;
        AccessibilityTraits = UIAccessibilityTrait.Adjustable;
        AccessibilityLabel = "Parallel requests";
        Render();
    }

    public int Value
    {
        get => _value;
        set
        {
            var clamped = Math.Clamp(value, LlmSettings.MinimumConcurrency, LlmSettings.MaximumConcurrency);

            if (_value != clamped)
            {
                _value = clamped;
                Motion.Spring(() =>
                {
                    Render();
                    LayoutBars();
                }, duration: 0.4, damping: 0.68);
            }
        }
    }

    void Render()
    {
        for (var index = 0; index < _bars.Length; index++)
        {
            _bars[index].BackgroundColor = index < _value ? Prism.Strand(index) : UIColor.SecondarySystemFill;
        }

        AccessibilityValue = _value == 1 ? "1 request" : $"{_value} requests";
    }

    public override CGSize IntrinsicContentSize => new(UIView.NoIntrinsicMetric, 40);

    public override bool CanBecomeFirstResponder => true;

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        LayoutBars();
    }

    void LayoutBars()
    {
        var width = (Bounds.Width - Gap * (_bars.Length - 1)) / _bars.Length;

        for (var index = 0; index < _bars.Length; index++)
        {
            var height = index < _value ? Bounds.Height : 12;
            _bars[index].Frame = new CGRect(index * (width + Gap), Bounds.Height - height, width, height);
        }
    }

    public override bool BeginTracking(UITouch touch, UIEvent? uiEvent)
    {
        BecomeFirstResponder();
        return ContinueTracking(touch, uiEvent);
    }

    public override bool ContinueTracking(UITouch touch, UIEvent? uiEvent)
    {
        var position = touch.LocationInView(this).X / Math.Max(1, Bounds.Width);
        SetFromUser((int)Math.Ceiling(position * _bars.Length));
        return true;
    }

    void SetFromUser(int value)
    {
        var previous = _value;
        Value = value;

        if (_value != previous)
        {
            SendActionForControlEvents(UIControlEvent.ValueChanged);
        }
    }

    public override void AccessibilityIncrement() => SetFromUser(_value + 1);

    public override void AccessibilityDecrement() => SetFromUser(_value - 1);

    public override void PressesBegan(NSSet<UIPress> presses, UIPressesEvent evt)
    {
        switch (presses.ToArray().FirstOrDefault()?.Key?.KeyCode)
        {
            case UIKeyboardHidUsage.KeyboardRightArrow or UIKeyboardHidUsage.KeyboardUpArrow:
                SetFromUser(_value + 1);
                break;
            case UIKeyboardHidUsage.KeyboardLeftArrow or UIKeyboardHidUsage.KeyboardDownArrow:
                SetFromUser(_value - 1);
                break;
            default:
                base.PressesBegan(presses, evt);
                break;
        }
    }
}

/// <summary>A cool progress ring that ends in a check mark.</summary>
sealed class ProgressRing : UIView
{
    readonly CAShapeLayer _track = new() { FillColor = null };
    readonly CAShapeLayer _value = new() { FillColor = null, LineCap = CAShapeLayer.CapRound, StrokeEnd = 0 };
    readonly CAGradientLayer _gradient = new()
    {
        Colors = [Prism.Mint.CGColor, Prism.Blue.CGColor],
        StartPoint = new CGPoint(0, 0),
        EndPoint = new CGPoint(1, 1)
    };
    readonly nfloat _thickness;

    public ProgressRing(nfloat thickness)
    {
        _thickness = thickness;
        _track.LineWidth = thickness;
        _value.LineWidth = thickness;
        _value.StrokeColor = UIColor.Black.CGColor;
        _gradient.Mask = _value;
        Layer.AddSublayer(_track);
        Layer.AddSublayer(_gradient);
        Prism.ObserveAppearance(this, static ring => ring.SetNeedsLayout());
        IsAccessibilityElement = false;
    }

    public double Progress
    {
        get => _value.StrokeEnd;
        set
        {
            CATransaction.Begin();
            CATransaction.AnimationDuration = Motion.IsReduced ? 0 : 0.6;
            CATransaction.AnimationTimingFunction = CAMediaTimingFunction.FromName(CAMediaTimingFunction.EaseOut);
            _value.StrokeEnd = (nfloat)Math.Clamp(value, 0, 1);
            CATransaction.Commit();
        }
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        var radius = (nfloat)(Math.Min(Bounds.Width, Bounds.Height) - _thickness) / 2;
        var path = UIBezierPath.FromArc(
            new CGPoint(Bounds.Width / 2, Bounds.Height / 2),
            radius,
            -(nfloat)Math.PI / 2,
            (nfloat)Math.PI * 1.5f,
            true);
        _track.Frame = Bounds;
        _gradient.Frame = Bounds;
        _value.Frame = Bounds;
        _track.Path = path.CGPath;
        _value.Path = path.CGPath;
        _track.StrokeColor = UIColor.TertiarySystemFill.GetResolvedColor(TraitCollection).CGColor;
    }
}

enum ShimmerState
{
    Queued,
    Active,
    Retrying
}

/// <summary>
/// The place of a translation that has not arrived. Light passes through it from
/// the warm side to the cool side while its request is active.
/// </summary>
sealed class ShimmerBar : UIView
{
    const double Period = 1.3;
    static readonly NSString SweepKey = new("sweep");

    /// <summary>The point where warm light becomes cool light. White would vanish on a white table.</summary>
    static readonly UIColor Core = UIColor.FromRGB(0xF4, 0xE7, 0x9A);
    readonly CAGradientLayer _light = new()
    {
        StartPoint = new CGPoint(0, 0.5),
        EndPoint = new CGPoint(1, 0.5),
        Opacity = 0
    };
    ShimmerState _state;

    public ShimmerBar()
    {
        BackgroundColor = UIColor.TertiarySystemFill;
        Layer.CornerRadius = 4;
        Layer.MasksToBounds = true;
        Layer.AddSublayer(_light);
        IsAccessibilityElement = false;
    }

    /// <param name="phase">A small offset for each row, so the light moves as one wave.</param>
    public void SetState(ShimmerState state, double phase)
    {
        _state = state;
        _light.RemoveAnimation(SweepKey);

        if (state == ShimmerState.Queued)
        {
            _light.Opacity = 0;
            return;
        }

        var isRetry = state == ShimmerState.Retrying;

        // Each end fades its own color. Clear black would leave a gray edge.
        _light.Colors = isRetry
            ? [Fade(Prism.Amber), Prism.Amber.CGColor, Fade(Prism.Amber)]
            :
            [
                Fade(Prism.Coral), Prism.Coral.CGColor, Prism.Amber.CGColor, Core.CGColor,
                Prism.Mint.CGColor, Prism.Blue.CGColor, Fade(Prism.Blue)
            ];
        _light.Opacity = 1;

        if (Motion.IsReduced)
        {
            _light.Locations = isRetry ? [0, 0.5, 1] : [0, 0.2, 0.35, 0.5, 0.65, 0.8, 1];
            _light.Opacity = 0.6f;
            return;
        }

        double[] band = isRetry ? [0, 0.5, 1] : [0, 0.26, 0.4, 0.5, 0.6, 0.74, 1];
        var period = isRetry ? Period * 2 : Period;
        var sweep = CABasicAnimation.FromKeyPath("locations");
        sweep.From = NSArray.FromNSObjects(band.Select(value => new NSNumber(value - 1.05)).ToArray());
        sweep.To = NSArray.FromNSObjects(band.Select(value => new NSNumber(value + 1.05)).ToArray());
        sweep.Duration = period;
        sweep.RepeatCount = float.PositiveInfinity;

        // All bars share one clock. A recycled row joins the wave at its place.
        var now = CAAnimation.CurrentMediaTime();
        sweep.BeginTime = Math.Floor(now / period) * period - period + phase % period;
        _light.AddAnimation(sweep, SweepKey);
    }

    static CGColor Fade(UIColor color) => color.ColorWithAlpha(0).CGColor;

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        _light.Frame = Bounds;
    }

    /// <summary>The system removes animations when the app hides. This starts them again.</summary>
    public void Resume(double phase) => SetState(_state, phase);
}
