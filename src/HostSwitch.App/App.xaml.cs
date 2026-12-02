using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using HostSwitch.Core;

namespace HostSwitch.App;

public partial class App : Application
{
    private Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Windows 설정의 라이트/다크를 따른다(Fluent 테마).
        ThemeMode = ThemeMode.System;
        // Windows '애니메이션 효과'가 꺼져 있으면 스위치도 움직이지 않게.
        Resources["SwitchTemplate"] = Resources[SystemParameters.ClientAreaAnimation ? "SwitchTemplateAnimated" : "SwitchTemplateStatic"];
        base.OnStartup(e);

        // --smoke <폴더>: CI가 창을 실제로 띄워 보는 시험. 진짜 hosts 대신 그 폴더의 hosts를 쓴다.
        var smokeDir = e.Args.Length == 2 && e.Args[0] == "--smoke" ? e.Args[1] : null;
        if (smokeDir is not null)
        {
            // 창 프로그램이라 콘솔이 없으므로 실패 까닭은 파일로 남긴다.
            DispatcherUnhandledException += (_, ex) =>
            {
                File.WriteAllText(Path.Combine(smokeDir, "smoke-error.txt"), ex.Exception.ToString());
                ex.Handled = true;
                Shutdown(1);
            };
            var svcSmoke = new HostSwitchService(new PhysicalFileSystem(), Path.Combine(smokeDir, "hosts"), Path.Combine(smokeDir, "data"));
            var w = new MainWindow(svcSmoke, smokeDir);
            MainWindow = w;
            w.Show();
            return;
        }

        _single = new Mutex(true, @"Local\HostSwitch.SingleInstance", out var first);
        if (!first)
        {
            MessageBox.Show("HostSwitch가 이미 열려 있습니다.\n작업 표시줄 오른쪽 아래(알림 영역)의 HostSwitch 아이콘을 눌러 보세요.",
                "HostSwitch", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUnhandled;
        var hosts = Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts");
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HostSwitch");
        var svc = new HostSwitchService(new PhysicalFileSystem(), hosts, data);
        var main = new MainWindow(svc, smokeDir: null);
        MainWindow = main;
        main.Show();
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show("뜻밖의 오류가 났습니다. hosts 파일은 쓰기 전에 늘 백업하므로, 문제가 있으면 [도구] → [백업 폴더 열기]를 보세요.\n\n" + e.Exception.Message,
            "HostSwitch", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _single?.Dispose();
        base.OnExit(e);
    }
}
