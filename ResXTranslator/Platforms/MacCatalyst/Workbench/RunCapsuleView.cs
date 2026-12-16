using CoreGraphics;
using UIKit;

namespace ResXTranslator.Workbench;

/// <summary>
/// One floating surface for the next step, the running translation, and its
/// result. It changes shape between the three, so the eye stays in one place.
/// </summary>
sealed class RunCapsuleView : UIView
{
    const double Height = 54;
    const double Radius = 27;
    const double SideMargin = 24;
    const double BottomMargin = 22;
    readonly UIVisualEffectView _glass = new(Prism.CreateGlass());
    CapsuleContent? _content;

    public RunCapsuleView()
    {
        Prism.SetCornerRadius(_glass, (nfloat)Radius);
        AddSubview(_glass);
    }

    /// <summary>Only the capsule takes clicks. The table stays usable around it.</summary>
    public override UIView? HitTest(CGPoint point, UIEvent? uievent)
    {
        var hit = base.HitTest(point, uievent);
        return hit == this ? null : hit;
    }

    public void ShowAction(string title, string symbol, Action action)
    {
        if (_content is ActionContent current)
        {
            current.Update(title, symbol, action);
            Motion.Spring(LayoutGlass, duration: 0.42, damping: 0.78);
            return;
        }

        Replace(new ActionContent(title, symbol, action), Prism.Indigo);
    }

    /// <summary>The fraction that the ring shows now.</summary>
    public double Progress => (_content as RunContent)?.Progress ?? 0;

    public void ShowRun(Action stop) => Replace(new RunContent(stop), null);

    public void UpdateRun(string title, string detail, double progress, bool isStopping) =>
        (_content as RunContent)?.Update(title, detail, progress, isStopping);

    public void ShowResult(
        WorkspaceOutcome outcome,
        string title,
        string detail,
        IReadOnlyList<(string Title, Action Action)> actions,
        Action dismiss)
    {
        Replace(new ResultContent(outcome, title, detail, actions, dismiss), null);
        UIAccessibility.PostNotification(
            UIAccessibilityPostNotification.Announcement,
            new Foundation.NSString($"{title}. {detail}"));
    }

    void Replace(CapsuleContent content, UIColor? tint)
    {
        var previous = _content;
        _content = content;
        content.Alpha = 0;
        _glass.ContentView.AddSubview(content);
        content.Frame = new CGRect(CGPoint.Empty, GetContentSize());
        content.LayoutIfNeeded();

        Motion.Fade(() => previous?.Alpha = 0, () => previous?.RemoveFromSuperview(), 0.12);
        Motion.Spring(
            () =>
            {
                _glass.Effect = Prism.CreateGlass(tint, tint is not null);

                if (!OperatingSystem.IsMacCatalystVersionAtLeast(26))
                {
                    _glass.ContentView.BackgroundColor = tint;
                }

                LayoutGlass();
            },
            duration: 0.52,
            damping: 0.8);
        UIView.Animate(0.26, Motion.IsReduced ? 0 : 0.1, UIViewAnimationOptions.CurveEaseOut, () => content.Alpha = 1, () => { });
    }

    CGSize GetContentSize()
    {
        var maximum = Math.Max(240, Bounds.Width - SideMargin * 2);
        var size = _content!.GetPreferredSize(maximum);
        return new CGSize(Math.Min(size.Width, maximum), Math.Max(Height, size.Height));
    }

    void LayoutGlass()
    {
        if (_content is null || Bounds.Width < 1)
        {
            return;
        }

        var size = GetContentSize();
        _glass.Frame = new CGRect(
            Math.Round((Bounds.Width - size.Width) / 2),
            Bounds.Height - size.Height - BottomMargin,
            size.Width,
            size.Height);
        _content.Frame = new CGRect(CGPoint.Empty, size);
    }

    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        LayoutGlass();
    }

    abstract class CapsuleContent : UIView
    {
        public abstract CGSize GetPreferredSize(double maximumWidth);
    }

    // ------------------------------------------------------------------ Action

    sealed class ActionContent : CapsuleContent
    {
        readonly UIControl _control = new();
        readonly UIImageView _icon = new() { TintColor = UIColor.White, ContentMode = UIViewContentMode.Center };
        readonly UILabel _label = Prism.CreateLabel(15, UIFontWeight.Semibold, UIColor.White);
        Action _action;

        public ActionContent(string title, string symbol, Action action)
        {
            _action = action;
            _control.AddSubviews(_icon, _label);
            _icon.UserInteractionEnabled = false;
            _control.AddTarget((_, _) => _action(), UIControlEvent.TouchUpInside);
            _control.AddTarget((_, _) => Motion.Press(_control, true, 0.95), UIControlEvent.TouchDown);
            _control.AddTarget(
                (_, _) => Motion.Press(_control, false),
                UIControlEvent.TouchUpInside | UIControlEvent.TouchUpOutside | UIControlEvent.TouchCancel);
            _control.IsAccessibilityElement = true;
            _control.AccessibilityTraits = UIAccessibilityTrait.Button;
            AddSubview(_control);
            SetText(title, symbol);
        }

        public void Update(string title, string symbol, Action action)
        {
            _action = action;

            if (_label.Text == title)
            {
                return;
            }

            UIView.Transition(
                _control,
                0.24,
                UIViewAnimationOptions.TransitionCrossDissolve,
                () => SetText(title, symbol),
                () => { });
        }

        void SetText(string title, string symbol)
        {
            _label.Text = title;
            _icon.Image = Prism.Symbol(symbol, 14, UIImageSymbolWeight.Semibold);
            _control.AccessibilityLabel = title;
            SetNeedsLayout();
        }

        public override CGSize GetPreferredSize(double maximumWidth) =>
            new(Math.Max(230, Math.Ceiling(_label.SizeThatFits(CGSize.Empty).Width) + 84), Height);

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            _control.Bounds = Bounds;
            _control.Center = new CGPoint(Bounds.Width / 2, Bounds.Height / 2);
            var text = Math.Ceiling(_label.SizeThatFits(CGSize.Empty).Width);
            var left = (Bounds.Width - text - 26) / 2;
            _icon.Frame = new CGRect(left, 0, 18, Bounds.Height);
            _label.Frame = new CGRect(left + 26, 0, text, Bounds.Height);
        }
    }

    // --------------------------------------------------------------------- Run

    sealed class RunContent : CapsuleContent
    {
        readonly ProgressRing _ring = new(3.6f);
        readonly UILabel _title = Prism.CreateCounterLabel(13, UIFontWeight.Semibold, UIColor.Label);
        readonly UILabel _detail = Prism.CreateCounterLabel(11.5f, UIFontWeight.Regular, UIColor.SecondaryLabel);
        readonly UIButton _stop;

        public RunContent(Action stop)
        {
            _stop = Prism.CreateQuietButton("Stop", stop, "stop.fill");
            AddSubviews(_ring, _title, _detail, _stop);
        }

        public double Progress => _ring.Progress;

        public void Update(string title, string detail, double progress, bool isStopping)
        {
            _title.Text = title;
            _detail.Text = detail;
            _ring.Progress = progress;
            _stop.Enabled = !isStopping;
        }

        public override CGSize GetPreferredSize(double maximumWidth) => new(392, Height);

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            _ring.Frame = new CGRect(8, 8, 38, 38);
            _stop.Frame = new CGRect(Bounds.Width - 96, 10, 86, 34);
            var width = Math.Max(0, _stop.Frame.X - 70);
            _title.Frame = new CGRect(58, 10, width, 18);
            _detail.Frame = new CGRect(58, 28, width, 16);
        }
    }

    // ------------------------------------------------------------------ Result

    sealed class ResultContent : CapsuleContent
    {
        const double TextLeft = 58;
        readonly UIView _badge = new();
        readonly UIImageView _icon = new() { ContentMode = UIViewContentMode.Center };
        readonly UILabel _title = Prism.CreateLabel(13, UIFontWeight.Semibold, UIColor.Label);
        readonly UILabel _detail = Prism.CreateLabel(11.5f, UIFontWeight.Regular, UIColor.SecondaryLabel);
        readonly List<UIButton> _buttons = [];
        readonly string _symbol;

        public ResultContent(
            WorkspaceOutcome outcome,
            string title,
            string detail,
            IReadOnlyList<(string Title, Action Action)> actions,
            Action dismiss)
        {
            (_symbol, var color) = outcome switch
            {
                WorkspaceOutcome.Succeeded => ("checkmark", Prism.Success),
                WorkspaceOutcome.Cancelled => ("stop.fill", Prism.Warning),
                _ => ("exclamationmark", Prism.Danger)
            };
            _badge.BackgroundColor = color.ColorWithAlpha(0.18f);
            _badge.Layer.CornerRadius = 19;
            _icon.TintColor = color;
            _badge.AddSubview(_icon);
            _title.Text = title;
            _detail.Text = detail;
            _detail.Lines = 4;
            AddSubviews(_badge, _title, _detail);

            foreach (var (actionTitle, action) in actions)
            {
                _buttons.Add(Prism.CreateQuietButton(actionTitle, action));
            }

            var close = Prism.CreateQuietButton(string.Empty, dismiss, "xmark");
            close.AccessibilityLabel = "Dismiss";
            _buttons.Add(close);
            AddSubviews(_buttons.ToArray());
        }

        public override void MovedToWindow()
        {
            base.MovedToWindow();

            if (Window is null || _icon.Image is not null)
            {
                return;
            }

            _icon.Image = Prism.Symbol(_symbol, 17, UIImageSymbolWeight.Bold);

            Motion.DrawSymbol(_icon);
        }

        static double GetButtonWidth(UIButton button) =>
            string.IsNullOrEmpty(button.Configuration?.Title)
                ? 34
                : Math.Ceiling(button.SizeThatFits(new CGSize(400, 34)).Width);

        double GetButtonsWidth() => _buttons.Sum(button => GetButtonWidth(button) + 8);

        public override CGSize GetPreferredSize(double maximumWidth)
        {
            var buttons = GetButtonsWidth() + 14;
            var natural = Math.Max(
                _title.SizeThatFits(CGSize.Empty).Width,
                Math.Min(360, _detail.SizeThatFits(new CGSize(10_000, 100)).Width));
            var width = Math.Min(maximumWidth, Math.Ceiling(TextLeft + natural + buttons + 8));
            var text = _detail.SizeThatFits(new CGSize(width - TextLeft - buttons, 200));
            return new CGSize(width, Math.Ceiling(text.Height) + 38);
        }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            var middle = Bounds.Height / 2;
            _badge.Frame = new CGRect(8, middle - 19, 38, 38);
            _icon.Frame = _badge.Bounds;
            var right = Bounds.Width - 10;

            for (var index = _buttons.Count - 1; index >= 0; index--)
            {
                var width = GetButtonWidth(_buttons[index]);
                right -= (nfloat)width;
                _buttons[index].Frame = new CGRect(right, middle - 17, width, 34);
                right -= 8;
            }

            var textWidth = Math.Max(0, right - TextLeft);
            var detail = _detail.SizeThatFits(new CGSize(textWidth, 200)).Height;
            var top = (Bounds.Height - 18 - detail) / 2;
            _title.Frame = new CGRect(TextLeft, top, textWidth, 18);
            _detail.Frame = new CGRect(TextLeft, top + 18, textWidth, detail);
        }
    }
}
