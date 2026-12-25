using Avalonia;
using Avalonia.Headless;
using CtrlShiftEsc.UI;

[assembly: AvaloniaTestApplication(typeof(CtrlShiftEsc.UI.Tests.TestAppBuilder))]

namespace CtrlShiftEsc.UI.Tests;

public sealed class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false,
            });
}
