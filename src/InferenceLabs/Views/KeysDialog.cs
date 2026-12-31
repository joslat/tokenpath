using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace InferenceLabs;

/// <summary>Enter keys once; they go straight into WSL (~/.inferencelabs.env, chmod 600) through a pipe.</summary>
public sealed class KeysDialog : Window
{
    bool _confirmOdd;

    public KeysDialog(AppState app)
    {
        Title = "Keys";
        Width = 640;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Background = Skin.Card;
        FontFamily = Skin.Sans;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var nv = new TextBox { PasswordChar = '•', PlaceholderText = "nvapi-…   (leave empty to keep the current one)", FontFamily = Skin.Mono };
        var hf = new TextBox { PasswordChar = '•', PlaceholderText = "hf_…   (leave empty to keep the current one)", FontFamily = Skin.Mono };
        var msg = Ui.T("", 13.5, Skin.Amb);
        Button? saveBtn = null;

        async void Save()
        {
            var n = nv.Text?.Trim() ?? "";
            var h = hf.Text?.Trim() ?? "";
            if (n.Length == 0 && h.Length == 0) { msg.Text = "Nothing to save."; return; }
            bool odd = (n.Length > 0 && !n.StartsWith("nvapi-")) || (h.Length > 0 && !h.StartsWith("hf_"));
            if (odd && !_confirmOdd)
            {
                msg.Text = "That doesn't look like the usual format (nvapi-… / hf_…). Click Save again to store it anyway.";
                _confirmOdd = true;
                return;
            }
            saveBtn!.IsEnabled = false;
            msg.Foreground = Skin.Soft;
            msg.Text = (ShellHost.Current.IsWsl ? "Saving in WSL…" : "Saving…");
            var err = await KeyStore.SaveAsync(app.Distro, n, h);
            nv.Text = hf.Text = "";
            if (err != null)
            {
                msg.Foreground = Skin.CriticalText;
                msg.Text = err;
                saveBtn.IsEnabled = true;
                return;
            }
            await app.RefreshKeysAsync();
            Close();
        }

        saveBtn = Ui.Btn((ShellHost.Current.IsWsl ? "Save in WSL" : "Save"), Save, "nv");
        var cancel = Ui.Btn("Cancel", Close);

        Content = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 12,
            Children =
            {
                Ui.T("Your keys", 20, Skin.Ink, FontWeight.SemiBold),
                Ui.T(ShellHost.Current.IsWsl
                    ? "Two ways to give the app your keys. (1) Windows user environment variables NVIDIA_API_KEY and HF_TOKEN (also accepted: HUGGING_FACE_INFERENCE_LABS_READ, HUGGING_FACE_HUB_TOKEN, NGC_API_KEY): the app passes them into WSL for each run through WSLENV, and they take priority. (2) This dialog: it stores them in your WSL home, in ~/.inferencelabs.env (readable only by you), sent through a pipe. Either way they never go on a command line, into a log, or back to the app."
                    : "Two ways to give the app your keys. (1) Environment variables NVIDIA_API_KEY and HF_TOKEN (also accepted: HUGGING_FACE_INFERENCE_LABS_READ, HUGGING_FACE_HUB_TOKEN, NGC_API_KEY) in the environment you start Tokenpath from: each run inherits them, and they take priority. (2) This dialog: it stores them in your home folder, in ~/.inferencelabs.env (readable only by you), sent through a pipe. Either way they never go on a command line, into a log, or back to the app.", 14, Skin.Soft),
                Ui.T("NVIDIA API key: build.nvidia.com, top right, API key.", 14, Skin.Ink, FontWeight.SemiBold),
                nv,
                Ui.T("Hugging Face token (read access): huggingface.co, Settings, Access Tokens. Needed for gated tokenizers and model downloads (Meta's Llama, for example) in later labs.", 14, Skin.Ink, FontWeight.SemiBold),
                hf,
                msg,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, saveBtn } },
            },
        };
    }
}
