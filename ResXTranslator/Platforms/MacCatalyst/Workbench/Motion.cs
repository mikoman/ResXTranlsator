using CoreAnimation;
using CoreGraphics;
using Foundation;
using Symbols;
using UIKit;

namespace ResXTranslator.Workbench;

/// <summary>
/// The shared motion of the Mac interface. Reduce Motion replaces each movement
/// with a short fade, so no action loses its feedback.
/// </summary>
static class Motion
{
    const double FadeDuration = 0.18;
    static readonly NSString RevealKey = new("reveal");

    public static bool IsReduced => UIAccessibility.IsReduceMotionEnabled;

    /// <summary>Moves or resizes views. The current position is the start of the next spring.</summary>
    public static void Spring(
        Action changes,
        Action? completed = null,
        double duration = 0.5,
        double damping = 0.86,
        double delay = 0)
    {
        if (IsReduced)
        {
            changes();
            completed?.Invoke();
            return;
        }

        UIView.AnimateNotify(
            duration,
            delay,
            (nfloat)damping,
            0,
            UIViewAnimationOptions.AllowUserInteraction | UIViewAnimationOptions.BeginFromCurrentState,
            changes,
            _ => completed?.Invoke());
    }

    public static void Fade(Action changes, Action? completed = null, double duration = FadeDuration) =>
        UIView.AnimateNotify(
            duration,
            0,
            UIViewAnimationOptions.AllowUserInteraction |
                UIViewAnimationOptions.BeginFromCurrentState |
                UIViewAnimationOptions.CurveEaseOut,
            changes,
            _ => completed?.Invoke());

    /// <summary>The small give of a pressed control.</summary>
    public static void Press(UIView view, bool isPressed, double scale = 0.97)
    {
        if (IsReduced)
        {
            Fade(() => view.Alpha = isPressed ? 0.7f : 1);
            return;
        }

        Spring(
            () => view.Transform = isPressed
                ? CGAffineTransform.MakeScale((nfloat)scale, (nfloat)scale)
                : CGAffineTransform.MakeIdentity(),
            duration: isPressed ? 0.16 : 0.42,
            damping: isPressed ? 1 : 0.62);
    }

    /// <summary>A new item rises into its place.</summary>
    public static void Rise(UIView view, double delay = 0, double distance = 14)
    {
        view.Alpha = 0;

        if (!IsReduced)
        {
            view.Transform = CGAffineTransform.MakeTranslation(0, (nfloat)distance);
        }

        UIView.AnimateNotify(
            IsReduced ? FadeDuration : 0.5,
            IsReduced ? 0 : delay,
            0.9f,
            0,
            UIViewAnimationOptions.AllowUserInteraction,
            () =>
            {
                view.Alpha = 1;
                view.Transform = CGAffineTransform.MakeIdentity();
            },
            _ => { });
    }

    /// <summary>An item that is no longer valid leaves toward its source.</summary>
    public static void Dissolve(UIView view, Action completed)
    {
        Fade(
            () =>
            {
                view.Alpha = 0;

                if (!IsReduced)
                {
                    view.Transform = CGAffineTransform.MakeTranslation(-12, 0);
                }
            },
            () =>
            {
                view.Alpha = 1;
                view.Transform = CGAffineTransform.MakeIdentity();
                completed();
            },
            0.28);
    }

    /// <summary>Light passes over the view and leaves its content behind it.</summary>
    public static void Reveal(UIView view, bool fromRight = false, double delay = 0, double duration = 0.62)
    {
        view.Layer.Mask = null;

        if (IsReduced)
        {
            view.Alpha = 0;
            Fade(() => view.Alpha = 1);
            return;
        }

        var mask = new CAGradientLayer
        {
            Frame = view.Bounds.Inset(-4, -6),
            StartPoint = new CGPoint(fromRight ? 1 : 0, 0.5),
            EndPoint = new CGPoint(fromRight ? 0 : 1, 0.5),
            Colors = [UIColor.Black.CGColor, UIColor.Black.CGColor, UIColor.Clear.CGColor],
            Locations = [0, 1, 1]
        };
        var sweep = CABasicAnimation.FromKeyPath("locations");
        sweep.From = NSArray.FromNSObjects(new NSNumber(-0.6), new NSNumber(-0.35), new NSNumber(0));
        sweep.To = NSArray.FromNSObjects(new NSNumber(0), new NSNumber(1), new NSNumber(1.35));
        sweep.Duration = duration;
        sweep.BeginTime = CAAnimation.CurrentMediaTime() + delay;
        sweep.FillMode = CAFillMode.Backwards;
        sweep.TimingFunction = new CAMediaTimingFunction(0.2f, 0.7f, 0.2f, 1f);

        CATransaction.Begin();
        CATransaction.CompletionBlock = () =>
        {
            if (view.Layer.Mask == mask)
            {
                view.Layer.Mask = null;
            }
        };
        view.Layer.Mask = mask;
        mask.AddAnimation(sweep, RevealKey);
        CATransaction.Commit();
    }

    /// <summary>A new symbol draws its own strokes.</summary>
    public static void DrawSymbol(UIImageView view)
    {
        if (IsReduced)
        {
            return;
        }

        if (OperatingSystem.IsMacCatalystVersionAtLeast(26))
        {
            view.AddSymbolEffect(NSSymbolDrawOnEffect.Create());
        }
        else if (OperatingSystem.IsMacCatalystVersionAtLeast(17))
        {
            view.AddSymbolEffect(NSSymbolBounceEffect.Create());
        }
    }

    /// <summary>The text starts in the color of the new light, then settles.</summary>
    public static void SettleColor(UILabel label, UIColor from, UIColor to, double duration = 0.9)
    {
        label.TextColor = from;
        UIView.Transition(
            label,
            IsReduced ? FadeDuration : duration,
            UIViewAnimationOptions.TransitionCrossDissolve | UIViewAnimationOptions.AllowUserInteraction,
            () => label.TextColor = to,
            () => { });
    }
}
