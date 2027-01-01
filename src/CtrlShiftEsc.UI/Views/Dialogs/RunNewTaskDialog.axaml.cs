using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using SkiaSharp;

namespace CtrlShiftEsc.UI.Views.Dialogs;

public sealed record RunNewTaskResult(string Command, bool RunElevated);

public partial class RunNewTaskDialog : Window
{
    private static readonly Lazy<byte[]> RunTitleIconPngBytes = new(RenderRunTitleIconPng);
    private static readonly Lazy<Bitmap> RunTitleIconBitmapLazy = new(() =>
    {
        using var ms = new MemoryStream(RunTitleIconPngBytes.Value, writable: false);
        return new Bitmap(ms);
    });

    internal static Bitmap TitleBarIconBitmap => RunTitleIconBitmapLazy.Value;

    private TextPresenter? _editableTextPresenter;

    public RunNewTaskDialog()
    {
        InitializeComponent();
        Icon = CreateRunTitleWindowIcon();
        WindowPlatformHelper.ApplyPlatformRenderingDefaults(this);
        UpdateOkState();
    }

    private static WindowIcon? CreateRunTitleWindowIcon()
    {
        try
        {
            using var ms = new MemoryStream(RunTitleIconPngBytes.Value, writable: false);
            return new WindowIcon(ms);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] RenderRunTitleIconPng()
    {
        using var bmp = new SKBitmap(32, 32, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);

        // Soft motion trails on the left matching Windows 11 Run dialog small icon
        using (var trailPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill })
        {
            foreach (float y in new[] { 6.5f, 12.0f, 17.5f, 23.0f })
            {
                using var shader = SKShader.CreateLinearGradient(
                    new SKPoint(1.0f, y),
                    new SKPoint(8.5f, y),
                    [new SKColor(0x52, 0xC4, 0xF5, 0x10), new SKColor(0x52, 0xC4, 0xF5, 0xB8)],
                    null,
                    SKShaderTileMode.Clamp);
                trailPaint.Shader = shader;
                canvas.DrawRect(1.0f, y, 7.5f, 2.2f, trailPaint);
            }
        }

        // Slanted outer Run window parallelogram
        using var outerPath = new SKPath();
        outerPath.MoveTo(9.0f, 5.5f);
        outerPath.LineTo(30.0f, 5.5f);
        outerPath.LineTo(27.0f, 26.5f);
        outerPath.LineTo(6.0f, 26.5f);
        outerPath.Close();

        using (var fillPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill })
        {
            using var fillShader = SKShader.CreateLinearGradient(
                new SKPoint(18f, 5.5f),
                new SKPoint(18f, 26.5f),
                [new SKColor(0xD8, 0xF3, 0xFC), new SKColor(0xB4, 0xE5, 0xFA)],
                null,
                SKShaderTileMode.Clamp);
            fillPaint.Shader = fillShader;
            canvas.DrawPath(outerPath, fillPaint);
        }

        using (var strokePaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.0f,
            StrokeJoin = SKStrokeJoin.Round,
        })
        {
            using var borderShader = SKShader.CreateLinearGradient(
                new SKPoint(18f, 5.5f),
                new SKPoint(18f, 26.5f),
                [new SKColor(0x28, 0xBE, 0xF4), new SKColor(0x10, 0x89, 0xE0)],
                null,
                SKShaderTileMode.Clamp);
            strokePaint.Shader = borderShader;
            canvas.DrawPath(outerPath, strokePaint);
        }

        // Inner slanted command prompt mini-card (white upper half + azure lower strip)
        using var innerPath = new SKPath();
        innerPath.MoveTo(12.8f, 11.2f);
        innerPath.LineTo(25.2f, 11.2f);
        innerPath.LineTo(23.8f, 21.0f);
        innerPath.LineTo(11.4f, 21.0f);
        innerPath.Close();

        canvas.Save();
        canvas.ClipPath(innerPath, antialias: true);
        using (var whitePaint = new SKPaint { IsAntialias = true, Color = SKColors.White })
        {
            canvas.DrawRect(10f, 10f, 17f, 7.2f, whitePaint);
        }
        using (var bluePaint = new SKPaint { IsAntialias = true, Color = new SKColor(0x17, 0x90, 0xE5) })
        {
            canvas.DrawRect(10f, 17.2f, 17f, 5.0f, bluePaint);
        }
        canvas.Restore();

        using (var innerStroke = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.6f,
            StrokeJoin = SKStrokeJoin.Round,
            Color = new SKColor(0x24, 0xAF, 0xEE),
        })
        {
            canvas.DrawPath(innerPath, innerStroke);
        }

        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public RunNewTaskDialog(IEnumerable<string> mruHistory, string? initialText = null, bool initialElevated = false) : this()
    {
        var items = mruHistory.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().Take(15).ToList();
        CommandInput.ItemsSource = items;
        if (!string.IsNullOrWhiteSpace(initialText))
        {
            CommandInput.Text = initialText;
        }
        else if (items.Count > 0)
        {
            CommandInput.Text = items[0];
        }

        RunElevatedCheckBox.IsChecked = initialElevated;
        UpdateOkState();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        WindowPlatformHelper.DisableMinimizeMaximizeButtons(this);
        if (CommandInput.FindDescendantOfType<TextBox>() is { } editableBox)
        {
            HookEditableTextPresenter(editableBox);
            editableBox.Focus();
            editableBox.SelectAll();
        }
        else
        {
            CommandInput.Focus();
        }

        UpdateOkState();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_editableTextPresenter is not null)
        {
            _editableTextPresenter.PropertyChanged -= OnEditablePresenterPropertyChanged;
            _editableTextPresenter = null;
        }

        base.OnClosed(e);
    }

    private void HookEditableTextPresenter(TextBox editableBox)
    {
        if (_editableTextPresenter is not null)
        {
            _editableTextPresenter.PropertyChanged -= OnEditablePresenterPropertyChanged;
        }

        _editableTextPresenter = editableBox.FindDescendantOfType<TextPresenter>();
        if (_editableTextPresenter is not null)
        {
            _editableTextPresenter.PropertyChanged += OnEditablePresenterPropertyChanged;
        }
    }

    private void OnEditablePresenterPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TextPresenter.PreeditTextProperty)
        {
            UpdateOkState();
        }
    }

    private void OnCommandInputPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ComboBox.TextProperty || e.Property == ComboBox.SelectedItemProperty)
        {
            UpdateOkState();
        }
    }

    private void UpdateOkState()
    {
        string text = CommandInput.Text ?? CommandInput.SelectedItem?.ToString() ?? string.Empty;
        string preedit = _editableTextPresenter?.PreeditText ?? string.Empty;
        OkButton.IsEnabled = !string.IsNullOrWhiteSpace(text) || !string.IsNullOrWhiteSpace(preedit);
    }

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        IStorageProvider? provider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (provider is null)
        {
            return;
        }

        try
        {
            IReadOnlyList<IStorageFile> files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = LocalizationService.Instance.GetString("Str.Dialog.RunTask.Title", "Create new task"),
                AllowMultiple = false,
            });
            if (files.Count > 0)
            {
                string? localPath = files[0].TryGetLocalPath();
                if (!string.IsNullOrWhiteSpace(localPath))
                {
                    CommandInput.Text = localPath.Contains(' ') ? $"\"{localPath}\"" : localPath;
                    UpdateOkState();
                }
            }
        }
        catch (Exception)
        {
            // Ignore file picker cancellation or headless unavailability.
        }
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        string raw = CommandInput.Text ?? CommandInput.SelectedItem?.ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(raw) && !string.IsNullOrWhiteSpace(_editableTextPresenter?.PreeditText))
        {
            raw = _editableTextPresenter.PreeditText!;
        }

        string cmd = raw.Trim();
        if (string.IsNullOrWhiteSpace(cmd))
        {
            return;
        }

        Close(new RunNewTaskResult(cmd, RunElevatedCheckBox.IsChecked == true));
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(null);
    }
}
