using System;
using System.Drawing;
using System.Windows.Forms;

namespace Dictees
{
    internal enum Mood { Wait, Done, Warning }

    /// <summary>Grande fenêtre de messages. La fermer la cache, sans rien interrompre.</summary>
    internal class StatusForm : Form
    {
        private readonly Label title = new Label();
        private readonly Label detail = new Label();
        private readonly Timer hideTimer = new Timer { Interval = 10000 };

        public event Action OpenFolder;

        public StatusForm()
        {
            // Mise à l'échelle à la fin, une fois tout en place : sinon la fenêtre reste trop petite
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "Dictées";
            Icon = AppIcon.Create();
            ClientSize = new Size(720, 460);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;

            title.Dock = DockStyle.Top;
            title.Height = 170;
            title.Font = new Font("Segoe UI", 28, FontStyle.Bold);
            title.ForeColor = Color.White;
            title.TextAlign = ContentAlignment.MiddleCenter;

            detail.Dock = DockStyle.Fill;
            detail.Font = new Font("Segoe UI", 16);
            detail.TextAlign = ContentAlignment.MiddleCenter;
            detail.Padding = new Padding(20, 5, 20, 5);

            var open = NewButton("Ouvrir le dossier des dictées", 360);
            open.Click += (sender, e) => { if (OpenFolder != null) OpenFolder(); };
            var close = NewButton("Fermer", 160);
            close.Click += (sender, e) => Hide();
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                FlowDirection = FlowDirection.RightToLeft,
                Height = 74,
                Padding = new Padding(8),
            };
            buttons.Controls.Add(close);
            buttons.Controls.Add(open);

            Controls.Add(detail);
            Controls.Add(title);
            Controls.Add(buttons);
            ResumeLayout(false);
            PerformAutoScale();
            PerformLayout();
            hideTimer.Tick += (sender, e) => { hideTimer.Stop(); Hide(); };
        }

        private static Button NewButton(string text, int width)
        {
            return new Button { Text = text, Size = new Size(width, 50), Font = new Font("Segoe UI", 14) };
        }

        /// <summary>Ne prend pas le clavier à une personne en train d'écrire.</summary>
        protected override bool ShowWithoutActivation { get { return true; } }

        /// <summary>Change le message, sans rouvrir la fenêtre si elle a été fermée.</summary>
        public void Update(Mood mood, string titleText, string detailText)
        {
            hideTimer.Stop();
            title.BackColor = mood == Mood.Wait ? Color.FromArgb(200, 60, 20)
                : mood == Mood.Warning ? Color.FromArgb(170, 95, 0) : Color.FromArgb(25, 125, 55);
            title.Text = titleText;
            detail.Text = detailText;
            TopMost = mood == Mood.Wait;
        }

        public void Open()
        {
            if (!Visible) Show();
        }

        public void Display(Mood mood, string titleText, string detailText)
        {
            Update(mood, titleText, detailText);
            Open();
        }

        public void DisplayBriefly(Mood mood, string titleText, string detailText)
        {
            Display(mood, titleText, detailText);
            // Au premier plan sans prendre le clavier
            TopMost = true;
            TopMost = false;
            hideTimer.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) hideTimer.Dispose();
            base.Dispose(disposing);
        }
    }
}
