using Avalonia;
using Avalonia.Headless;
using CtrlShiftEsc.UI;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(CtrlShiftEsc.UI.Tests.TestAppBuilder))]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace CtrlShiftEsc.UI.Tests;

public sealed class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .ConfigureFonts(fm => CtrlShiftEsc.UI.Helpers.BundledFontCollection.RegisterWith(fm))
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false,
            });
}
