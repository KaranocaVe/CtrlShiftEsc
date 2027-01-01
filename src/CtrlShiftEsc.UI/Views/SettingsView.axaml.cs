using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.ViewModels;

namespace CtrlShiftEsc.UI.Views;

public partial class SettingsView : UserControl
{
    private readonly FrameAnimator _windowMgmtAnimator = new();
    private readonly FrameAnimator _otherOptionsAnimator = new();
    private SettingsViewModel? _vm;

    public SettingsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_vm is null && DataContext is SettingsViewModel vm)
        {
            AttachVm(vm);
        }
        else
        {
            SyncExpandersImmediate();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachVm();
        _windowMgmtAnimator.Cancel();
        _otherOptionsAnimator.Cancel();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        DetachVm();

        if (DataContext is SettingsViewModel vm)
        {
            AttachVm(vm);
        }
    }

    private void AttachVm(SettingsViewModel vm)
    {
        _vm = vm;
        vm.PropertyChanged += OnVmPropertyChanged;
        SyncExpandersImmediate();
    }

    private void DetachVm()
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = null;
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        if (e.PropertyName == nameof(SettingsViewModel.IsWindowManagementExpanded))
        {
            AnimateExpander(WindowManagementBody, _windowMgmtAnimator, _vm.IsWindowManagementExpanded);
        }
        else if (e.PropertyName == nameof(SettingsViewModel.IsOtherOptionsExpanded))
        {
            AnimateExpander(OtherOptionsBody, _otherOptionsAnimator, _vm.IsOtherOptionsExpanded);
        }
    }

    private void SyncExpandersImmediate()
    {
        if (_vm is null)
        {
            return;
        }

        SnapExpander(WindowManagementBody, _windowMgmtAnimator, _vm.IsWindowManagementExpanded);
        SnapExpander(OtherOptionsBody, _otherOptionsAnimator, _vm.IsOtherOptionsExpanded);
    }

    private static void SnapExpander(Border? body, FrameAnimator animator, bool expanded)
    {
        if (body is null)
        {
            return;
        }

        animator.Cancel();
        body.IsVisible = expanded;
        body.MaxHeight = double.PositiveInfinity;
        body.Opacity = 1.0;
    }

    private static void AnimateExpander(Border? body, FrameAnimator animator, bool expanded)
    {
        if (body is null)
        {
            return;
        }

        if (!MotionPolicy.IsEnabled)
        {
            SnapExpander(body, animator, expanded);
            return;
        }

        double width = body.Bounds.Width > 0 ? body.Bounds.Width : 600.0;
        if (expanded)
        {
            double fromHeight = body.IsVisible && double.IsFinite(body.Bounds.Height) ? body.Bounds.Height : 0.0;
            body.MaxHeight = double.PositiveInfinity;
            body.IsVisible = true;
            body.Measure(new Size(width, double.PositiveInfinity));
            double targetHeight = Math.Max(48.0, body.DesiredSize.Height);

            animator.Run(
                body,
                MotionPolicy.ExpanderDuration,
                MotionPolicy.DecelerateEasing,
                eased =>
                {
                    body.MaxHeight = fromHeight + ((targetHeight - fromHeight) * eased);
                    body.Opacity = 0.72 + (0.28 * eased);
                },
                onCompleted: () =>
                {
                    body.MaxHeight = double.PositiveInfinity;
                    body.Opacity = 1.0;
                });
        }
        else
        {
            if (!body.IsVisible)
            {
                return;
            }

            double fromHeight = body.Bounds.Height > 0 ? body.Bounds.Height : body.DesiredSize.Height;
            if (fromHeight <= 1.0)
            {
                SnapExpander(body, animator, false);
                return;
            }

            animator.Run(
                body,
                MotionPolicy.ExpanderDuration,
                MotionPolicy.AccelerateEasing,
                eased =>
                {
                    body.MaxHeight = Math.Max(0.0, fromHeight * (1.0 - eased));
                    body.Opacity = Math.Max(0.0, 1.0 - (0.35 * eased));
                },
                onCompleted: () =>
                {
                    body.IsVisible = false;
                    body.MaxHeight = double.PositiveInfinity;
                    body.Opacity = 1.0;
                });
        }
    }
}
