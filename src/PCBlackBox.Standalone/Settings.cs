using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace PCBlackBox
{
    class Settings
    {
        public string Shop = "";
        public int CpuLimit = 98, GpuLimit = 90;
        public int Level = 2, Hours = 4;
        private readonly string path;

        public Settings(string dir)
        {
            path = Path.Combine(dir, "settings.txt");
            try
            {
                foreach (string l in File.ReadAllLines(path, Encoding.UTF8))
                {
                    int eq = l.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = l.Substring(0, eq), v = l.Substring(eq + 1);
                    int n;
                    bool num = int.TryParse(v, out n);
                    if (k == "SHOP") Shop = v;
                    else if (k == "CPULIMIT" && num) CpuLimit = Math.Max(70, Math.Min(105, n));
                    else if (k == "GPULIMIT" && num) GpuLimit = Math.Max(70, Math.Min(100, n));
                    else if (k == "LEVEL" && num) Level = Math.Max(0, Math.Min(2, n)); // "강"은 매번 직접 고르게 한다
                    else if (k == "HOURS" && (n == 1 || n == 2 || n == 4 || n == 8)) Hours = n;
                }
            }
            catch { }
        }

        public void Save()
        {
            try { File.WriteAllText(path, string.Format("SHOP={0}\r\nCPULIMIT={1}\r\nGPULIMIT={2}\r\nLEVEL={3}\r\nHOURS={4}\r\n", Shop, CpuLimit, GpuLimit, Level, Hours), Encoding.UTF8); } catch { }
        }
    }

    class SettingsDialog : Form
    {
        public SettingsDialog(Settings st, float s)
        {
            Text = "설정";
            Font = new Font("Malgun Gothic", 12 * s, GraphicsUnit.Pixel);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size((int)(380 * s), (int)(250 * s));

            Func<string, int, Label> label = delegate(string t, int y)
            {
                var l = new Label { Text = t, Location = new Point((int)(16 * s), (int)((y + 3) * s)), AutoSize = true };
                Controls.Add(l);
                return l;
            };
            label("매장명 (보고서에 표시)", 18);
            var shop = new TextBox { Text = st.Shop, MaxLength = 40, Location = new Point((int)(180 * s), (int)(18 * s)), Width = (int)(184 * s) };
            label("CPU 과열 중지 온도 (°C)", 54);
            var cpu = new NumericUpDown { Minimum = 70, Maximum = 105, Value = st.CpuLimit, Location = new Point((int)(180 * s), (int)(54 * s)), Width = (int)(70 * s) };
            label("GPU 과열 중지 온도 (°C)", 90);
            var gpu = new NumericUpDown { Minimum = 70, Maximum = 100, Value = st.GpuLimit, Location = new Point((int)(180 * s), (int)(90 * s)), Width = (int)(70 * s) };
            var hint = label("이 온도가 5초 이상 이어지면 부하를 멈추고 검사를 중단합니다.", 122);
            hint.ForeColor = SystemColors.GrayText;

            var blog = new LinkLabel { Text = "공식 블로그", AutoSize = true, Location = new Point((int)(16 * s), (int)(162 * s)) };
            blog.LinkClicked += delegate { try { Process.Start("https://blog.naver.com/pcpara"); } catch { } };
            var lic = new LinkLabel { Text = "오픈소스 고지", AutoSize = true, Location = new Point((int)(110 * s), (int)(162 * s)) };
            lic.LinkClicked += delegate { ShowNotices(s); };

            var ok = new Button { Text = "저장", DialogResult = DialogResult.OK, Size = new Size((int)(84 * s), (int)(32 * s)), Location = new Point((int)(188 * s), (int)(202 * s)) };
            var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, Size = new Size((int)(84 * s), (int)(32 * s)), Location = new Point((int)(280 * s), (int)(202 * s)) };
            ok.Click += delegate { st.Shop = shop.Text.Trim(); st.CpuLimit = (int)cpu.Value; st.GpuLimit = (int)gpu.Value; st.Save(); };
            Controls.AddRange(new Control[] { shop, cpu, gpu, blog, lic, ok, cancel });
            AcceptButton = ok;
            CancelButton = cancel;
        }

        private void ShowNotices(float s)
        {
            var sb = new StringBuilder();
            var names = new System.Collections.Generic.List<string> { "notices.md" };
            foreach (string n in typeof(SettingsDialog).Assembly.GetManifestResourceNames()) if (n.StartsWith("license.")) names.Add(n);
            foreach (string n in names)
            {
                Stream st = typeof(SettingsDialog).Assembly.GetManifestResourceStream(n);
                if (st != null) using (var r = new StreamReader(st, Encoding.UTF8)) sb.AppendLine(r.ReadToEnd()).AppendLine();
            }
            using (var f = new Form { Text = "오픈소스 고지", StartPosition = FormStartPosition.CenterParent, ClientSize = new Size((int)(560 * s), (int)(400 * s)), ShowInTaskbar = false, MinimizeBox = false })
            {
                string text = sb.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n");
                f.Controls.Add(new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Text = text, Font = Font });
                f.ShowDialog(this);
            }
        }
    }
}
