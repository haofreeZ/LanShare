using System;
using System.Threading;
using System.Windows.Forms;

namespace LanShare
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, "Global\\LanShare.SingleInstance", out created))
            {
                if (!created)
                {
                    MessageBox.Show("局域网共享已经在运行了。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
        }
    }
}
