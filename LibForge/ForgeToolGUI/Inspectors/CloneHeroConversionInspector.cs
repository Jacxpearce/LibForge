using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using LibForge.CloneHero;
using LibForge.Util;

namespace ForgeToolGUI.Inspectors
{
  /// <summary>
  /// Converts Clone Hero song folders and .sng files into an RB4 PKG.
  /// The layout is built in code (no designer file) to keep it easy to edit.
  /// </summary>
  public class CloneHeroConversionInspector : Inspector
  {
    readonly ListBox songList = new ListBox();
    readonly TextBox idBox = new TextBox();
    readonly TextBox descriptionBox = new TextBox();
    readonly TextBox contentIdBox = new TextBox();
    readonly CheckBox euCheckBox = new CheckBox();
    readonly CheckBox volumeCheckBox = new CheckBox();
    readonly NumericUpDown qualityBox = new NumericUpDown();
    readonly ComboBox outputBox = new ComboBox();
    readonly CheckBox shortFolderCheckBox = new CheckBox();

    const string OutputPkg = "PKG file";
    const string OutputFolder = "Extracted folder";
    const string OutputBoth = "PKG file + Extracted folder";
    readonly Button addFolderButton = new Button();
    readonly Button addSngButton = new Button();
    readonly Button clearButton = new Button();
    readonly Button buildButton = new Button();
    readonly TextBox logBox = new TextBox();
    readonly Dictionary<string, LibForge.SongData.SongData> metadata = new Dictionary<string, LibForge.SongData.SongData>(StringComparer.OrdinalIgnoreCase);
    bool building;

    public CloneHeroConversionInspector()
    {
      BuildLayout();
      UpdateState();
    }

    void BuildLayout()
    {
      Size = new Size(760, 560);
      var root = new TableLayoutPanel
      {
        Dock = DockStyle.Fill,
        ColumnCount = 1,
        RowCount = 4,
        Padding = new Padding(6)
      };
      root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
      root.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
      root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
      root.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
      Controls.Add(root);

      var intro = new Label
      {
        Text = "Add Clone Hero songs (song folders, .sng files, or a folder containing many songs), "
          + "then build an RB4 PKG. Drag and drop works too. Delete removes the selected song.",
        Dock = DockStyle.Fill,
        AutoSize = false
      };
      root.Controls.Add(intro, 0, 0);

      var listPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
      listPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
      listPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
      songList.Dock = DockStyle.Fill;
      songList.HorizontalScrollbar = true;
      songList.AllowDrop = true;
      songList.SelectionMode = SelectionMode.MultiExtended;
      songList.DragEnter += (s, e) => e.Effect = DragDropEffects.Copy;
      songList.DragDrop += (s, e) =>
      {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddPaths(files);
      };
      songList.KeyUp += (s, e) =>
      {
        if ((e.KeyCode == Keys.Delete || e.KeyCode == Keys.Back) && !building)
        {
          foreach (var item in songList.SelectedItems.OfType<string>().ToList())
          {
            songList.Items.Remove(item);
            metadata.Remove(item);
          }
          UpdateState();
        }
      };
      listPanel.Controls.Add(songList, 0, 0);

      var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown };
      addFolderButton.Text = "Add folder...";
      addFolderButton.Width = 140;
      addFolderButton.Click += (s, e) =>
      {
        using (var fbd = new FolderBrowserDialog { Description = "Pick a Clone Hero song folder, or a folder containing many songs" })
        {
          if (fbd.ShowDialog() == DialogResult.OK) AddPaths(new[] { fbd.SelectedPath });
        }
      };
      addSngButton.Text = "Add .sng files...";
      addSngButton.Width = 140;
      addSngButton.Click += (s, e) =>
      {
        using (var ofd = new OpenFileDialog { Multiselect = true, Filter = "Clone Hero songs (*.sng;song.ini;notes.mid;notes.chart)|*.sng;song.ini;notes.mid;notes.chart|All files|*.*" })
        {
          if (ofd.ShowDialog() == DialogResult.OK) AddPaths(ofd.FileNames);
        }
      };
      clearButton.Text = "Clear";
      clearButton.Width = 140;
      clearButton.Click += (s, e) =>
      {
        songList.Items.Clear();
        metadata.Clear();
        UpdateState();
      };
      buttons.Controls.Add(addFolderButton);
      buttons.Controls.Add(addSngButton);
      buttons.Controls.Add(clearButton);
      listPanel.Controls.Add(buttons, 1, 0);
      root.Controls.Add(listPanel, 0, 1);

      var options = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, AutoSize = true };
      options.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
      options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
      options.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
      options.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
      Label L(string text) => new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 0, 0) };

      idBox.Dock = DockStyle.Fill;
      idBox.MaxLength = 16;
      idBox.CharacterCasing = CharacterCasing.Upper;
      idBox.TextChanged += (s, e) => UpdateContentId();
      euCheckBox.Text = "EU (SCEE) package";
      euCheckBox.AutoSize = true;
      euCheckBox.CheckedChanged += (s, e) => UpdateContentId();
      options.Controls.Add(L("Package ID (16 chars):"), 0, 0);
      options.Controls.Add(idBox, 1, 0);
      options.Controls.Add(euCheckBox, 2, 0);

      descriptionBox.Dock = DockStyle.Fill;
      descriptionBox.MaxLength = 127;
      options.Controls.Add(L("Description:"), 0, 1);
      options.Controls.Add(descriptionBox, 1, 1);
      options.SetColumnSpan(descriptionBox, 3);

      contentIdBox.Dock = DockStyle.Fill;
      contentIdBox.ReadOnly = true;
      options.Controls.Add(L("Content ID:"), 0, 2);
      options.Controls.Add(contentIdBox, 1, 2);
      options.SetColumnSpan(contentIdBox, 3);

      qualityBox.DecimalPlaces = 1;
      qualityBox.Increment = 0.1M;
      qualityBox.Minimum = -0.1M;
      qualityBox.Maximum = 1.0M;
      qualityBox.Value = 0.7M;
      qualityBox.Width = 60;
      volumeCheckBox.Text = "Lower volume 3 dB";
      volumeCheckBox.Checked = true;
      volumeCheckBox.AutoSize = true;
      options.Controls.Add(L("Audio quality:"), 0, 3);
      var qualityRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
      qualityRow.Controls.Add(qualityBox);
      qualityRow.Controls.Add(new Label { Text = "(-0.1 to 1.0; higher is better and bigger)", AutoSize = true, Padding = new Padding(0, 6, 0, 0) });
      options.Controls.Add(qualityRow, 1, 3);
      options.Controls.Add(volumeCheckBox, 2, 3);

      outputBox.DropDownStyle = ComboBoxStyle.DropDownList;
      outputBox.Items.AddRange(new object[] { OutputPkg, OutputFolder, OutputBoth });
      outputBox.SelectedIndex = 0;
      outputBox.Width = 260;
      shortFolderCheckBox.Text = "Short folder name";
      new ToolTip().SetToolTip(shortFolderCheckBox, "Name the extracted folder with only the 16-character ID (drops the UP8802-CUSA02084_00- / EP8802-CUSA02901_00- prefix).");
      shortFolderCheckBox.AutoSize = true;
      shortFolderCheckBox.Enabled = false;
      outputBox.SelectedIndexChanged += (s, e) =>
      {
        buildButton.Text = (string)outputBox.SelectedItem == OutputFolder ? "Build folder..." : "Build PKG...";
        shortFolderCheckBox.Enabled = !building && (string)outputBox.SelectedItem != OutputPkg;
      };
      options.Controls.Add(L("Output:"), 0, 4);
      options.Controls.Add(outputBox, 1, 4);
      options.Controls.Add(shortFolderCheckBox, 2, 4);

      buildButton.Text = "Build PKG...";
      buildButton.Width = 140;
      buildButton.Height = 30;
      buildButton.Click += buildButton_Click;
      options.Controls.Add(buildButton, 3, 4);
      root.Controls.Add(options, 0, 2);

      logBox.Dock = DockStyle.Fill;
      logBox.Multiline = true;
      logBox.ReadOnly = true;
      logBox.ScrollBars = ScrollBars.Both;
      logBox.WordWrap = false;
      logBox.Font = new Font(FontFamily.GenericMonospace, 9f);
      root.Controls.Add(logBox, 0, 3);
    }

    void Log(string message)
    {
      if (InvokeRequired)
      {
        BeginInvoke(new Action<string>(Log), message);
        return;
      }
      logBox.AppendText(message + Environment.NewLine);
    }

    void AddPaths(IEnumerable<string> paths)
    {
      foreach (var path in paths)
      {
        foreach (var song in CloneHeroSource.FindSongs(path))
        {
          if (metadata.ContainsKey(song)) continue;
          try
          {
            metadata[song] = CloneHeroConverter.PeekMetadata(song);
            songList.Items.Add(song);
          }
          catch (Exception e)
          {
            Log($"Skipping {song}: {e.Message}");
          }
        }
      }
      UpdateState();
    }

    void UpdateState()
    {
      var datas = songList.Items.OfType<string>().Select(s => metadata[s]).ToList();
      buildButton.Enabled = !building && datas.Count > 0 && contentIdBox.Text.Length == 36;
      if (datas.Count == 0)
      {
        idBox.Text = "";
        descriptionBox.Text = "";
      }
      else
      {
        idBox.Text = PkgCreator.GenId(datas);
        descriptionBox.Text = PkgCreator.GenDesc(datas);
      }
      UpdateContentId();
    }

    void UpdateContentId()
    {
      var txt = new Regex("[^a-zA-Z0-9]").Replace(idBox.Text, "").ToUpperInvariant();
      contentIdBox.Text = euCheckBox.Checked ? $"EP8802-CUSA02901_00-{txt}" : $"UP8802-CUSA02084_00-{txt}";
      buildButton.Enabled = !building && songList.Items.Count > 0 && contentIdBox.Text.Length == 36;
    }

    void SetBuilding(bool value)
    {
      building = value;
      addFolderButton.Enabled = addSngButton.Enabled = clearButton.Enabled = !value;
      idBox.Enabled = descriptionBox.Enabled = euCheckBox.Enabled = qualityBox.Enabled = volumeCheckBox.Enabled = outputBox.Enabled = !value;
      shortFolderCheckBox.Enabled = !value && (string)outputBox.SelectedItem != OutputPkg;
      buildButton.Enabled = !value && songList.Items.Count > 0 && contentIdBox.Text.Length == 36;
    }

    async void buildButton_Click(object sender, EventArgs e)
    {
      var mode = (string)outputBox.SelectedItem;
      bool writePkg = mode != OutputFolder;
      bool writeFolder = mode != OutputPkg;
      string pkgPath = null, folderPath = null;
      var folderName = PkgCreator.ExtractedFolderName(contentIdBox.Text, shortFolderCheckBox.Checked);
      if (writePkg)
      {
        using (var sfd = new SaveFileDialog { FileName = contentIdBox.Text + ".pkg", Filter = "PS4 package (*.pkg)|*.pkg" })
        {
          if (sfd.ShowDialog() != DialogResult.OK) return;
          pkgPath = sfd.FileName;
        }
        if (writeFolder)
          folderPath = Path.Combine(Path.GetDirectoryName(pkgPath), folderName);
      }
      else
      {
        using (var fbd = new FolderBrowserDialog { Description = "Where should the extracted folder go? A new folder for the package is created inside it." })
        {
          if (fbd.ShowDialog() != DialogResult.OK) return;
          folderPath = Path.Combine(fbd.SelectedPath, folderName);
        }
      }
      if (folderPath != null && Directory.Exists(folderPath) && Directory.EnumerateFileSystemEntries(folderPath).Any())
      {
        if (MessageBox.Show($"{folderPath} already exists. Files with the same names will be overwritten. Continue?",
          "Folder exists", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
          return;
      }
      var paths = songList.Items.OfType<string>().ToList();
      var contentId = contentIdBox.Text;
      var desc = descriptionBox.Text;
      var eu = euCheckBox.Checked;
      var options = new CloneHeroConvertOptions
      {
        WorkDir = Path.Combine(Path.GetTempPath(), "forgetool_ch_" + Guid.NewGuid().ToString("N")),
        AudioQuality = (float)qualityBox.Value,
        PadVolumes = volumeCheckBox.Checked
      };
      SetBuilding(true);
      Log($"Converting {paths.Count} song(s)...");
      try
      {
        await Task.Run(() =>
        {
          try
          {
            var songs = CloneHeroConverter.ConvertSongs(paths, options, Log);
            if (songs.Count == 0)
            {
              Log("No songs could be converted.");
              return;
            }
            if (folderPath != null)
            {
              Log("Writing extracted folder...");
              PkgCreator.DLCSongsToFolder(songs, contentId, desc, eu, folderPath);
              Log($"Wrote {folderPath}");
            }
            if (pkgPath != null)
            {
              Log("Building PKG...");
              PkgCreator.BuildPkg(songs, contentId, desc, eu, pkgPath, Log);
              Log($"Wrote {pkgPath}");
            }
            Log($"Converted {songs.Count} of {paths.Count} song(s).");
          }
          finally
          {
            if (Directory.Exists(options.WorkDir))
              Directory.Delete(options.WorkDir, true);
          }
        });
      }
      catch (Exception ex)
      {
        Log("Error: " + ex.Message);
      }
      finally
      {
        SetBuilding(false);
      }
    }
  }
}
