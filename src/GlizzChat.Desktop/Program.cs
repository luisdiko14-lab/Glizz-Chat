using System.Windows.Forms;

namespace GlizzChat.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        var choice = MessageBox.Show(
            "Keep this device signed in?\n\nYes — save your session, cookies and app data on this Windows account so Glizz Chat can restore your session next time.\n\nNo — use a temporary private profile that is cleared when you close the app.",
            "Glizz Chat · Remember this device",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2);
        Application.Run(new MainForm(rememberDevice: choice == DialogResult.Yes));
    }
}