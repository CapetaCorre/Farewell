using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace FarewellImporter
{
    internal sealed class MainForm : Form
    {
        readonly TextBox file = new TextBox(), name = new TextBox(), game = new TextBox(), log = new TextBox();
        readonly ComboBox character = new ComboBox();
        readonly CheckBox hide = new CheckBox(), turn = new CheckBox();
        readonly PictureBox picture = new PictureBox();
        readonly Button install = new Button();
        string filled = "";

        public MainForm(string initial)
        {
            Text = "Farewell Importer " + Program.Version;
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(720, 520);
            MinimumSize = new Size(620, 460);
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;

            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 7, Padding = new Padding(12) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            for (int i = 0; i < 6; i++) grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(grid);

            var hint = new Label { AutoSize = true, Margin = new Padding(3, 0, 3, 10), Text = "Arraste um modelo para esta janela (.glb, .gltf, .vrm, .fbx, .obj, .stl ou .pmx)." };
            grid.Controls.Add(hint, 0, 0); grid.SetColumnSpan(hint, 3);
            Row(grid, 1, "Modelo", file, Browse("Procurar...", PickFile));
            Row(grid, 2, "Nome da skin", name, null);
            character.DropDownStyle = ComboBoxStyle.DropDownList;
            foreach (string c in Converter.Characters) character.Items.Add(c == "Any" ? "Todas" : c);
            character.SelectedIndex = 0;
            Row(grid, 3, "Personagem", character, null);
            Row(grid, 4, "Pasta do jogo", game, Browse("Procurar...", PickGame));

            var line = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
            hide.Text = "Esconder a arma original"; hide.AutoSize = true;
            turn.Text = "Girar 180 graus"; turn.AutoSize = true;
            line.Controls.Add(hide); line.Controls.Add(turn);
            grid.Controls.Add(line, 1, 5);
            install.Text = "Instalar"; install.AutoSize = true; install.Click += delegate { StartInstall(); };
            grid.Controls.Add(install, 2, 5);
            AcceptButton = install;

            log.Multiline = true; log.ReadOnly = true; log.ScrollBars = ScrollBars.Vertical; log.Dock = DockStyle.Fill;
            picture.Width = 220; picture.Dock = DockStyle.Right; picture.SizeMode = PictureBoxSizeMode.Zoom;
            var bottom = new Panel { Dock = DockStyle.Fill };
            bottom.Controls.Add(log); bottom.Controls.Add(picture);
            grid.Controls.Add(bottom, 0, 6); grid.SetColumnSpan(bottom, 3);

            DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += (s, e) => { var f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f != null && f.Length > 0) SetFile(f[0]); };
            game.Text = Game.Find() ?? "";
            if (initial != null) SetFile(initial);
        }

        static void Row(TableLayoutPanel g, int row, string label, Control c, Control extra)
        {
            g.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
            c.Dock = DockStyle.Fill;
            g.Controls.Add(c, 1, row);
            if (extra != null) g.Controls.Add(extra, 2, row); else g.SetColumnSpan(c, 2);
        }

        static Button Browse(string text, Action act)
        {
            var b = new Button { Text = text, AutoSize = true };
            b.Click += delegate { act(); };
            return b;
        }

        void SetFile(string path)
        {
            file.Text = path;
            if (name.Text == filled) name.Text = filled = Path.GetFileNameWithoutExtension(path);
        }

        void PickFile()
        {
            using (var d = new OpenFileDialog { Filter = "Modelos 3D|*.glb;*.gltf;*.vrm;*.fbx;*.obj;*.stl;*.pmx|Todos os arquivos|*.*" })
                if (d.ShowDialog(this) == DialogResult.OK) SetFile(d.FileName);
        }

        void PickGame()
        {
            using (var d = new FolderBrowserDialog { Description = "Pasta onde fica o rwby-ge.exe", SelectedPath = game.Text })
                if (d.ShowDialog(this) == DialogResult.OK) game.Text = d.SelectedPath;
        }

        void StartInstall()
        {
            var o = new Options { Input = file.Text.Trim().Trim('"'), Name = name.Text, HideWeapon = hide.Checked, Yaw = turn.Checked ? 180 : 0, Character = Converter.Characters[character.SelectedIndex] };
            string dir = game.Text.Trim();
            if (o.Input.Length == 0) { log.Text = "Escolha um modelo primeiro."; return; }
            if (!Game.Valid(dir)) { log.Text = "Escolha a pasta do jogo, onde fica o rwby-ge.exe."; return; }
            string id = Converter.SkinId(string.IsNullOrWhiteSpace(o.Name) ? Path.GetFileNameWithoutExtension(o.Input) : o.Name.Trim());
            bool replace = false;
            if (Directory.Exists(Path.Combine(Game.SkinsDir(dir), id)))
            {
                if (MessageBox.Show(this, "Já existe uma skin chamada '" + id + "'. Trocar? A antiga fica guardada em Skins\\_antigas.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                replace = true;
            }
            install.Enabled = false;
            UseWaitCursor = true;
            log.Text = "Convertendo...";
            var w = new BackgroundWorker();
            w.DoWork += (s, e) => { e.Result = Game.Install(o, dir, replace); };
            w.RunWorkerCompleted += (s, e) => Finished(e);
            w.RunWorkerAsync();
        }

        void Finished(RunWorkerCompletedEventArgs e)
        {
            install.Enabled = true;
            UseWaitCursor = false;
            if (e.Error != null)
            {
                log.Text = e.Error is OutOfMemoryException ? "Faltou memória para este modelo. Reduza a malha ou as texturas."
                    : e.Error is ImportException || e.Error is IOException || e.Error is UnauthorizedAccessException ? e.Error.Message
                    : "Erro inesperado. Copie este texto e envie para o autor do mod:\r\n\r\n" + e.Error;
                return;
            }
            var r = (Result)e.Result;
            log.Text = (Program.Summary(r) + "\n\nPronto. No jogo: Insert > Skins > Recarregar Lista.").Replace("\r\n", "\n").Replace("\n", "\r\n");
            Image old = picture.Image;
            using (var ms = new MemoryStream(File.ReadAllBytes(Path.Combine(r.Folder, "preview.png")))) using (Image i = Image.FromStream(ms)) picture.Image = new Bitmap(i);
            if (old != null) old.Dispose();
        }
    }
}
