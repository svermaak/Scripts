using System.Net.Sockets;

namespace FileTransfer;

internal sealed class MainForm : Form
{
    private readonly Button sendButton = new() { Text = "Send...", Width = 120, Height = 40 };
    private readonly Button receiveButton = new() { Text = "Receive", Width = 120, Height = 40 };
    private readonly Button cancelButton = new() { Text = "Cancel", Width = 120, Height = 40, Enabled = false };
    private readonly Label statusLabel = new() { Dock = DockStyle.Fill, Text = "Choose Send or Receive." };
    private readonly ProgressBar progressBar = new() { Dock = DockStyle.Fill };
    private CancellationTokenSource? cancellation;
    private string lastHost = "";

    public MainForm()
    {
        Text = "File Transfer";
        ClientSize = new Size(480, 200);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;

        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([sendButton, receiveButton, cancelButton]);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        layout.Controls.Add(buttons, 0, 0);
        layout.Controls.Add(statusLabel, 0, 1);
        layout.Controls.Add(progressBar, 0, 2);
        Controls.Add(layout);

        sendButton.Click += async (_, _) => await SendAsync();
        receiveButton.Click += async (_, _) => await ReceiveAsync();
        cancelButton.Click += (_, _) => cancellation?.Cancel();
        FormClosing += (_, _) => cancellation?.Cancel();
    }

    private async Task SendAsync()
    {
        using var dialog = new OpenFileDialog { Title = "Choose a file to send" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        var host = InputDialog.Show(this, "Send to", "Receiver's computer name or IP address:", lastHost);
        if (string.IsNullOrEmpty(host)) return;
        lastHost = host;

        var path = dialog.FileName;
        await RunAsync((status, progress, ct) => Sender.SendAsync(host, path, status, progress, ct));
    }

    private Task ReceiveAsync() =>
        RunAsync((status, progress, ct) => Receiver.ReceiveAsync(offer => Invoke(() => AskToSave(offer)), status, progress, ct));

    private string? AskToSave(FileOffer offer)
    {
        Activate();
        var answer = MessageBox.Show(
            this,
            $"{offer.SenderName} wants to send you {offer.FileName} ({FormatSize(offer.Size)}).\n\nAccept it?",
            "Incoming file",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return null;

        using var dialog = new SaveFileDialog { Title = "Save incoming file", FileName = offer.FileName };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    }

    private async Task RunAsync(Func<IProgress<string>, IProgress<int>, CancellationToken, Task<string>> operation)
    {
        using var cts = new CancellationTokenSource();
        cancellation = cts;
        SetBusy(true);
        var status = new Progress<string>(text => statusLabel.Text = text);
        var progress = new Progress<int>(percent => progressBar.Value = percent);
        try
        {
            statusLabel.Text = await Task.Run(() => operation(status, progress, cts.Token), cts.Token);
        }
        catch (Exception) when (cts.IsCancellationRequested)
        {
            statusLabel.Text = "Cancelled.";
        }
        catch (Exception ex) when (ex is IOException or SocketException or ProtocolException or UnauthorizedAccessException)
        {
            statusLabel.Text = $"Failed: {ex.Message}";
        }
        finally
        {
            cancellation = null;
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        sendButton.Enabled = !busy;
        receiveButton.Enabled = !busy;
        cancelButton.Enabled = busy;
        if (busy) progressBar.Value = 0;
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} bytes" : $"{size:0.#} {units[unit]}";
    }
}
