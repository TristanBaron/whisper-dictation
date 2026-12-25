using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Dictees
{
    /// <summary>Réglages, remplis une fois par le développeur à l'installation.</summary>
    internal class SettingsForm : Form
    {
        private class Choice
        {
            public Volume Volume;
            public override string ToString()
            {
                return Volume.Label + " (" + (Volume.Root == null ? "débranché" : Volume.Root.TrimEnd('\\')) + ")";
            }
        }

        private readonly Settings current;
        private readonly StateStore store;
        private readonly TextBox url = new TextBox();
        private readonly TextBox user = new TextBox();
        private readonly TextBox password = new TextBox { UseSystemPasswordChar = true };
        private readonly TextBox computer = new TextBox();
        private readonly ComboBox recorder = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly CheckBox processExisting = new CheckBox
        {
            Text = "Traiter aussi les enregistrements déjà présents",
            AutoSize = true,
        };
        private readonly TextBox documents = new TextBox();
        private readonly TextBox program = new TextBox();
        private readonly Button test = NewButton("Tester la connexion");
        private readonly Label result = new Label { AutoSize = true, MaximumSize = new Size(460, 0) };

        public SettingsForm(Settings current, StateStore store)
        {
            this.current = current;
            this.store = store;

            // Mise à l'échelle à la fin, une fois tout en place : sinon la fenêtre reste trop petite
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = current == null ? "Installation de Dictées" : "Dictées : réglages";
            Icon = AppIcon.Create();
            Font = new Font("Segoe UI", 10);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(740, 530);

            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                Padding = new Padding(14),
                AutoScroll = true,
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddRow(table, "Adresse du site", url);
            AddRow(table, "Identifiant", user);
            AddRow(table, "Mot de passe", password);
            AddRow(table, "Nom de ce PC", computer);
            AddRow(table, "", new Label
            {
                Text = "Différent sur chaque PC. Ne plus le changer ensuite.",
                AutoSize = true,
                ForeColor = Color.DimGray,
            });
            var refresh = NewButton("Actualiser");
            refresh.Click += (sender, e) => FillRecorders();
            AddRow(table, "Dictaphone", WithButton(recorder, refresh));
            if (!store.Data.Initialized) AddRow(table, "", processExisting);
            AddRow(table, "Dossier des dictées", WithButton(documents, BrowseButton(documents, "Où ranger les documents ?")));
            if (current == null)
                AddRow(table, "Installer dans", WithButton(program, BrowseButton(program, "Où installer le programme ?")));
            test.Click += (sender, e) => TestConnection();
            AddRow(table, "", test);
            AddRow(table, "", result);

            var save = NewButton(current == null ? "Installer" : "Enregistrer");
            save.Click += (sender, e) => SaveSettings();
            var cancel = NewButton("Annuler");
            cancel.DialogResult = DialogResult.Cancel;
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                FlowDirection = FlowDirection.RightToLeft,
                Height = 54,
                Padding = new Padding(8),
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(save);
            Controls.Add(table);
            Controls.Add(buttons);
            CancelButton = cancel;
            ResumeLayout(false);
            PerformAutoScale();
            PerformLayout();

            if (current != null)
            {
                url.Text = current.ServerUrl;
                user.Text = current.User;
                password.Text = current.GetPassword();
            }
            computer.Text = current != null ? current.ComputerName : Environment.MachineName;
            var folders = current ?? new Settings();
            documents.Text = folders.GetDocumentsDir();
            program.Text = folders.GetProgramDir();
            FillRecorders();
        }

        private static Button NewButton(string text)
        {
            return new Button { Text = text, AutoSize = true, Padding = new Padding(6, 2, 6, 2) };
        }

        private static void AddRow(TableLayoutPanel table, string caption, Control control)
        {
            var row = table.RowCount++;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(new Label { Text = caption, AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, 0, row);
            if (control is TextBox || control is TableLayoutPanel) control.Dock = DockStyle.Fill;
            table.Controls.Add(control, 1, row);
        }

        private static Control WithButton(Control field, Button button)
        {
            var row = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, AutoSize = true, Margin = new Padding(0) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            field.Dock = DockStyle.Fill;
            field.Margin = new Padding(3, 7, 3, 3);
            row.Controls.Add(field, 0, 0);
            row.Controls.Add(button, 1, 0);
            return row;
        }

        private Button BrowseButton(TextBox field, string question)
        {
            var button = NewButton("Parcourir...");
            button.Click += (sender, e) =>
            {
                using (var dialog = new FolderBrowserDialog { Description = question, SelectedPath = field.Text })
                    if (dialog.ShowDialog(this) == DialogResult.OK) field.Text = dialog.SelectedPath;
            };
            return button;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // Petit écran ou gros caractères : le contenu défile, les boutons restent visibles
            var available = Screen.FromControl(this).WorkingArea;
            if (Height > available.Height)
            {
                Height = available.Height;
                Top = available.Top;
            }
        }

        private void FillRecorders()
        {
            var choices = Volume.All().Select(v => new Choice { Volume = v }).ToList();
            var selected = current != null
                ? choices.FirstOrDefault(c => c.Volume.Matches(current))
                : choices.FirstOrDefault(c => c.Volume.Label.IndexOf("KODAK", StringComparison.OrdinalIgnoreCase) >= 0);
            if (selected == null && current != null)
            {
                selected = new Choice
                {
                    Volume = new Volume { Label = current.VolumeLabel, Serial = current.VolumeSerial },
                };
                choices.Insert(0, selected);
            }
            recorder.Items.Clear();
            recorder.Items.AddRange(choices.ToArray<object>());
            recorder.SelectedItem = selected;
        }

        private async void TestConnection()
        {
            test.Enabled = false;
            ShowResult("Connexion en cours...", Color.Black);
            string address = url.Text, name = user.Text.Trim(), secret = password.Text;
            string problem = null;
            try { await Task.Run(() => new ServerApi(address, name, secret).Ping()); }
            catch (ServerException error)
            {
                problem = error.Message;
                Log.Write("Test de connexion : " + error);
            }
            if (IsDisposed) return;
            test.Enabled = true;
            if (problem == null) ShowResult("La connexion fonctionne.", Color.DarkGreen);
            else ShowResult(problem, Color.Firebrick);
        }

        private void ShowResult(string text, Color color)
        {
            result.ForeColor = color;
            result.Text = text;
        }

        private void SaveSettings()
        {
            var problems = new List<string>();
            try { ServerApi.ParseUrl(url.Text); }
            catch (ServerException error) { problems.Add(error.Message); }
            if (user.Text.Trim() == "") problems.Add("L'identifiant est vide.");
            if (password.Text == "") problems.Add("Le mot de passe est vide.");
            if (computer.Text.Trim() == "") problems.Add("Le nom du PC est vide.");
            var choice = recorder.SelectedItem as Choice;
            if (choice == null) problems.Add("Branchez le dictaphone, puis choisissez-le dans la liste.");
            string documentsDir = null, programDir = null;
            try
            {
                programDir = current == null ? Folders.ForProgram(program.Text) : current.GetProgramDir();
                documentsDir = Folders.ForDocuments(documents.Text, programDir);
                if (problems.Count == 0)
                {
                    if (current == null) Folders.EnsureWritable(programDir);
                    Folders.EnsureWritable(documentsDir);
                }
            }
            catch (ArgumentException error) { problems.Add(error.Message); }
            if (problems.Count > 0)
            {
                ShowResult(string.Join("\n", problems), Color.Firebrick);
                return;
            }

            var settings = new Settings
            {
                ServerUrl = url.Text.Trim(),
                User = user.Text.Trim(),
                ComputerName = computer.Text.Trim(),
                VolumeSerial = choice.Volume.Serial,
                VolumeLabel = choice.Volume.Label,
                // Vide pour l'emplacement par défaut : il suivra le Bureau s'il est déplacé
                ProgramDir = programDir == AppPaths.Data ? null : programDir,
                DocumentsDir = documentsDir == AppPaths.DefaultDocuments ? null : documentsDir,
            };
            settings.SetPassword(password.Text);
            try
            {
                if (choice.Volume.Root != null) Engine.Initialize(store, choice.Volume.Root, processExisting.Checked);
                settings.Save();
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException)) throw;
                ShowResult("Enregistrement impossible : " + error.Message, Color.Firebrick);
                return;
            }
            DialogResult = DialogResult.OK;
        }
    }
}
