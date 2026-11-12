using System.Text;
using System.Windows.Forms;

namespace VirtualVision.TestTarget;

/// <summary>
/// A small line-control program: an IP field, a Connect button that logs to a text box, a list box and a file, a button
/// that makes the window refuse to close, and one that crashes. Writes its log file in the encoding given as the first
/// argument (UTF-8 by default).
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = args.Length > 0 ? Encoding.GetEncoding(args[0]) : new UTF8Encoding(false);
        ApplicationConfiguration.Initialize();
        Application.Run(new TargetForm(encoding));
    }
}

internal sealed class TargetForm : Form
{
    private readonly TextBox _ip = new() { Name = "txtIp", Text = "192.168.0.10", Left = 10, Top = 10, Width = 150 };
    private readonly Button _connect = new() { Name = "btnConnect", Text = "연결(&C)", Left = 170, Top = 10, Width = 90 };
    private readonly Button _refuse = new() { Name = "btnRefuse", Text = "닫기 거부", Left = 270, Top = 10, Width = 90 };
    private readonly Button _crash = new() { Name = "btnCrash", Text = "Crash", Left = 370, Top = 10, Width = 60 };
    private readonly Button _disabled = new() { Name = "btnDisabled", Text = "Disabled", Left = 440, Top = 10, Width = 70, Enabled = false };
    private readonly Button _dialog = new() { Name = "btnDialog", Text = "Dialog", Left = 520, Top = 10, Width = 60 };
    private readonly TextBox _log = new() { Name = "txtLog", Multiline = true, Left = 10, Top = 40, Width = 500, Height = 120 };
    private readonly ListBox _list = new() { Name = "lstLog", Left = 10, Top = 170, Width = 500, Height = 100 };
    private readonly Encoding _encoding;
    private bool _refuseClose;

    public TargetForm(Encoding encoding)
    {
        _encoding = encoding;
        Text = "VirtualVision Test Target";
        Width = 540;
        Height = 320;
        Width = 620;
        Controls.AddRange([_ip, _connect, _refuse, _crash, _disabled, _dialog, _log, _list]);
        _dialog.Click += (_, _) => Log("dialog: " + AskCameraSdk());
        _connect.Click += (_, _) => Log($"연결 시도: {_ip.Text}");
        _refuse.Click += (_, _) => _refuseClose = true;
        _crash.Click += (_, _) => Environment.Exit(7);
        FormClosing += (_, e) => e.Cancel = _refuseClose;
        Log("시작");
    }

    // Like a camera SDK's message when no frame grabber is fitted: a modal window that waits for an answer.
    private string AskCameraSdk()
    {
        using var box = new Form { Text = "Camera SDK", Width = 300, Height = 140 };
        var label = new Label { Text = "No frame grabber found", Left = 10, Top = 10, Width = 260 };
        var skip = new Button { Name = "btnSkip", Text = "&Skip", Left = 10, Top = 50, DialogResult = DialogResult.Ignore };
        var retry = new Button { Name = "btnRetry", Text = "Retry", Left = 100, Top = 50, DialogResult = DialogResult.Retry };
        box.Controls.AddRange([label, skip, retry]);
        return box.ShowDialog(this) == DialogResult.Ignore ? "skip" : "retry";
    }

    private void Log(string line)
    {
        _log.AppendText(line + "\r\n");
        _list.Items.Add(line);
        File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "target.log"), line + "\r\n", _encoding);
    }
}
