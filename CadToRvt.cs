// CAD to RVT - Revit 2026 add-in (single file)
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using System.Windows.Media.Imaging;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using DrawingColor = System.Drawing.Color;
using DrawingPoint = System.Drawing.Point;
using RvtColor = Autodesk.Revit.DB.Color;
using WinFormsTimer = System.Windows.Forms.Timer;
using Form = System.Windows.Forms.Form;
using Control = System.Windows.Forms.Control;
using ComboBox = System.Windows.Forms.ComboBox;
using TextBox = System.Windows.Forms.TextBox;
using Panel = System.Windows.Forms.Panel;
using static CadToRvt.Ui;
using Rectangle = System.Drawing.Rectangle;

namespace CadToRvt
{
    public class CadToRvtApplication : IExternalApplication
    {
        // Logo file that must sit in the same folder as CadToRvt.dll
        private const string IconFileName = "cadtorvt.png";

        public Result OnStartup(UIControlledApplication application)
        {
            RibbonPanel panel = application.CreateRibbonPanel("CAD to RVT");
            string assemblyPath = Assembly.GetExecutingAssembly().Location;

            var btnData = new PushButtonData(
                "CadToRvtBtn",
                "CAD to\nRVT",
                assemblyPath,
                "CadToRvt.CadToRvtCommand")
            {
                ToolTip = "Reads blocks from an imported DWG, gets their base point and places Revit families at those coordinates."
            };

            // Logo: looked up next to CadToRvt.dll first, then in the folder that holds the .addin file
            string iconPath = FindIcon(Path.GetDirectoryName(assemblyPath));
            if (iconPath != null)
            {
                try
                {
                    btnData.LargeImage = LoadImage(iconPath, 32);
                    btnData.Image = LoadImage(iconPath, 16);
                }
                catch
                {
                    // A broken image must never stop the add-in from loading
                }
            }

            panel.AddItem(btnData);
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;

        private static string FindIcon(string dllFolder)
        {
            string[] folders = { dllFolder, string.IsNullOrEmpty(dllFolder) ? null : Path.GetDirectoryName(dllFolder) };
            string[] names = { IconFileName, "CadToRvt.png", "icon.png" };
            foreach (string folder in folders)
            {
                if (string.IsNullOrEmpty(folder)) continue;
                foreach (string name in names)
                {
                    string candidate = Path.Combine(folder, name);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return null;
        }

        private static BitmapImage LoadImage(string path, int decodeSize)
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.DecodePixelWidth = decodeSize;
            bmp.DecodePixelHeight = decodeSize;
            bmp.CacheOption = BitmapCacheOption.OnLoad; // loads fully so the file is not locked
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class CadToRvtCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var uiapp = commandData.Application;
                var uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null)
                {
                    Msg.Show("There is no active document in Revit.", "CAD to RVT", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return Result.Cancelled;
                }

                var app = new CadToRvtApp(uidoc);
                app.Run();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                // Show the real error and where it happened instead of Revit's generic dialog
                string where = ex.StackTrace ?? string.Empty;
                if (where.Length > 1500) where = where.Substring(0, 1500);
                Msg.Show(ex.GetType().Name + ": " + ex.Message + "\n\n" + where, "CAD to RVT - Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    internal sealed class BlockRecord
    {
        public string Name { get; set; }
        public XYZ Point { get; set; }
        public double Angle { get; set; }
        public bool Mirrored { get; set; }
    }

    internal sealed class PlacementJob
    {
        public List<XYZ> Points { get; set; }
        public FamilySymbol Symbol { get; set; }
        public List<(string Name, string Value)> ParamPairs { get; set; }
        public string BlockName { get; set; }
    }

    internal sealed class HistoryEntry
    {
        public string DisplayText { get; set; }
        public string BlockName { get; set; }
        public int? FamilyIndex { get; set; }
        public string InfoText { get; set; }
        public string SearchText { get; set; }
    }

    /// <summary>An editable parameter of a family (instance or type) offered in the Instance 1/2 dropdowns.</summary>
    internal sealed class ParamInfo
    {
        public string Name { get; set; }
        public bool IsInstance { get; set; }
        public StorageType Storage { get; set; }
        public ForgeTypeId DataType { get; set; }
        public string CurrentValue { get; set; }
    }

    /// <summary>One row of a suggestion popup: either a selectable item or a group header.</summary>
    internal sealed class SuggestItem
    {
        public string Text { get; set; }
        public string Detail { get; set; }
        public bool IsHeader { get; set; }

        public string Display => IsHeader || string.IsNullOrEmpty(Detail) ? Text : Text + "   ·  " + Detail;
        public override string ToString() => Display;
    }

    internal sealed class WindowOwner : IWin32Window
    {
        public WindowOwner(IntPtr handle) { Handle = handle; }
        public IntPtr Handle { get; }
    }

    internal static class Theme
    {
        public static readonly DrawingColor Bg = DrawingColor.FromArgb(44, 51, 63);          // #2C333F
        public static readonly DrawingColor Panel = DrawingColor.FromArgb(52, 60, 74);       // #343C4A
        public static readonly DrawingColor Input = DrawingColor.FromArgb(35, 41, 51);       // #232933
        public static readonly DrawingColor Border = DrawingColor.FromArgb(74, 85, 104);     // #4A5568
        public static readonly DrawingColor Text = DrawingColor.FromArgb(230, 237, 243);     // #E6EDF3
        public static readonly DrawingColor Muted = DrawingColor.FromArgb(154, 166, 184);    // #9AA6B8
        public static readonly DrawingColor Accent = DrawingColor.FromArgb(88, 199, 120);    // #58C778
        public static readonly DrawingColor AccentDim = DrawingColor.FromArgb(38, 82, 58);
        public static readonly DrawingColor Hover = DrawingColor.FromArgb(66, 76, 94);
        public static readonly DrawingColor Selection = DrawingColor.FromArgb(58, 71, 92);
        public static readonly DrawingColor DangerBg = DrawingColor.FromArgb(84, 45, 50);
        public static readonly DrawingColor DangerFg = DrawingColor.FromArgb(255, 150, 150);
        public static readonly DrawingColor DangerBorder = DrawingColor.FromArgb(150, 80, 86);
        public static readonly DrawingColor Warning = DrawingColor.FromArgb(232, 176, 64);
        public static readonly DrawingColor Info = DrawingColor.FromArgb(96, 165, 250);
        public static readonly DrawingColor InfoDim = DrawingColor.FromArgb(34, 62, 104);
        public static readonly DrawingColor ListPlaced = DrawingColor.FromArgb(88, 199, 120);
        public static readonly DrawingColor ListFamilies = DrawingColor.FromArgb(110, 175, 255);
        public static readonly DrawingColor ListPending = DrawingColor.FromArgb(232, 176, 64);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hWnd, string appName, string idList);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>Asks Windows to render scrollbars / combo arrows of a control in dark mode (best effort).</summary>
        public static void DarkNative(Control c, string theme = "DarkMode_Explorer")
        {
            EventHandler apply = (s, e) =>
            {
                try { SetWindowTheme(c.Handle, theme, null); } catch { }
            };
            if (c.IsHandleCreated) apply(c, EventArgs.Empty);
            else c.HandleCreated += apply;
        }

        public static void DarkTitleBar(Form f)
        {
            EventHandler apply = (s, e) =>
            {
                try
                {
                    int on = 1;
                    if (DwmSetWindowAttribute(f.Handle, 20, ref on, sizeof(int)) != 0)
                        DwmSetWindowAttribute(f.Handle, 19, ref on, sizeof(int));
                }
                catch { }
            };
            if (f.IsHandleCreated) apply(f, EventArgs.Empty);
            else f.HandleCreated += apply;
        }
    }

    internal static class TextTools
    {
        public static string Normalize(string text)
        {
            string decomposed = (text ?? string.Empty).Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (char c in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            }
            return sb.ToString().ToLowerInvariant();
        }
    }

    internal sealed class ThemedGroup : GroupBox
    {
        public ThemedGroup()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            Size sz = TextRenderer.MeasureText(e.Graphics, Text, Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            int top = sz.Height / 2;
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawRectangle(pen, 0, top, Width - 1, Height - top - 1);
            using (var br = new SolidBrush(BackColor))
                e.Graphics.FillRectangle(br, 6, 0, sz.Width + 6, sz.Height);
            TextRenderer.DrawText(e.Graphics, Text, Font, new DrawingPoint(9, 0), Theme.Text, TextFormatFlags.NoPadding);
        }
    }

    internal sealed class NoFocusButton : Button
    {
        public NoFocusButton() { SetStyle(ControlStyles.Selectable, false); }
    }

    internal sealed class NoFocusListBox : ListBox
    {
        public NoFocusListBox() { SetStyle(ControlStyles.Selectable, false); }
    }

    internal sealed class DarkDropRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (var br = new SolidBrush(Theme.Input))
                e.Graphics.FillRectangle(br, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }
    }

    /// <summary>
    /// Editable text box with a live-filtered suggestion popup. Free text is always allowed:
    /// the popup only offers suggestions, it never forces the value to match one.
    /// The popup is closed by a mouse watcher (not by focus changes), so its scrollbar works
    /// even when the window is a modeless form running next to Revit.
    /// </summary>
    internal sealed class SuggestBox : Panel
    {
        private const int RowHeight = 22;
        private const int HeaderHeight = 34;
        private const int MaxPopupHeight = 240;

        private readonly TextBox _txt;
        private readonly NoFocusButton _btn;
        private readonly NoFocusListBox _list;
        private readonly ToolStripDropDown _drop;
        private readonly ToolStripControlHost _host;
        private readonly WinFormsTimer _watch;
        private readonly Font _headerFont;
        private List<SuggestItem> _shown = new List<SuggestItem>();
        private bool _suppress;
        private bool _lastShowAll;
        private int _hot = -1;

        /// <summary>Returns the suggestions, or null while they are still being loaded (RefreshSuggestions is called when ready).</summary>
        public Func<IReadOnlyList<SuggestItem>> ItemsProvider { get; set; }

        public string PlaceholderText
        {
            get => _txt.PlaceholderText;
            set => _txt.PlaceholderText = value;
        }

        public override string Text
        {
            get => _txt.Text;
            set
            {
                _suppress = true;
                try { _txt.Text = value ?? string.Empty; }
                finally { _suppress = false; }
            }
        }

        public SuggestBox()
        {
            SetStyle(ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Input;
            Size = new Size(140, 24);

            _headerFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);

            _txt = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Input,
                ForeColor = Theme.Text
            };

            _btn = new NoFocusButton
            {
                Text = "▾",
                FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Input,
                ForeColor = Theme.Muted,
                TabStop = false
            };
            _btn.FlatAppearance.BorderSize = 0;
            _btn.FlatAppearance.MouseOverBackColor = Theme.Hover;
            _btn.FlatAppearance.MouseDownBackColor = Theme.Selection;

            _list = new NoFocusListBox
            {
                DrawMode = DrawMode.OwnerDrawVariable,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Input,
                ForeColor = Theme.Text,
                IntegralHeight = false,
                TabStop = false
            };
            Theme.DarkNative(_list);

            _host = new ToolStripControlHost(_list)
            {
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                AutoSize = false
            };
            _drop = new ToolStripDropDown
            {
                AutoClose = false,
                Padding = Padding.Empty,
                DropShadowEnabled = false,
                Renderer = new DarkDropRenderer(),
                BackColor = Theme.Input
            };
            _drop.Items.Add(_host);

            // Closes the popup when the mouse is pressed anywhere outside the popup and outside this box.
            // Pressing inside the popup (list, scrollbar) never closes it.
            _watch = new WinFormsTimer { Interval = 60 };
            _watch.Tick += (s, e) =>
            {
                if (!_drop.Visible)
                {
                    _watch.Stop();
                    return;
                }
                if (System.Windows.Forms.Control.MouseButtons == System.Windows.Forms.MouseButtons.None) return;
                DrawingPoint p = Cursor.Position;
                if (!_drop.Bounds.Contains(p) && !RectangleToScreen(ClientRectangle).Contains(p))
                    HidePopup();
            };

            Controls.Add(_txt);
            Controls.Add(_btn);
            OnResize(EventArgs.Empty);

            _txt.TextChanged += (s, e) =>
            {
                OnTextChanged(EventArgs.Empty);
                if (!_suppress && _txt.Focused)
                    ShowFiltered(false);
            };
            _txt.MouseUp += (s, e) => { if (!_drop.Visible) ShowFiltered(false); };
            _txt.GotFocus += (s, e) => Invalidate();
            _txt.LostFocus += (s, e) =>
            {
                Invalidate();
                if (!IsHandleCreated) return;
                BeginInvoke(new Action(() =>
                {
                    // Tabbing away closes the popup; pressing the mouse inside the popup (scrollbar) does not.
                    if (!_txt.Focused && System.Windows.Forms.Control.MouseButtons == System.Windows.Forms.MouseButtons.None)
                        HidePopup();
                }));
            };
            _txt.KeyDown += OnTextKeyDown;

            _btn.MouseDown += (s, e) =>
            {
                if (_drop.Visible)
                {
                    HidePopup();
                    return;
                }
                _txt.Focus();
                ShowFiltered(true);
            };

            _list.MeasureItem += (s, e) =>
            {
                if (e.Index >= 0 && e.Index < _shown.Count)
                    e.ItemHeight = _shown[e.Index].IsHeader ? HeaderHeight : RowHeight;
            };
            _list.DrawItem += DrawListItem;
            _list.MouseDown += (s, e) =>
            {
                int i = _list.IndexFromPoint(e.Location);
                if (i >= 0 && i < _shown.Count && !_shown[i].IsHeader)
                    Commit(i);
            };
            _list.MouseMove += (s, e) =>
            {
                int i = _list.IndexFromPoint(e.Location);
                if (i >= 0 && i < _shown.Count && _shown[i].IsHeader) i = -1;
                if (i != _hot)
                {
                    _hot = i;
                    _list.Invalidate();
                }
            };
            _list.MouseLeave += (s, e) =>
            {
                _hot = -1;
                _list.Invalidate();
            };

            HandleDestroyed += (s, e) => HidePopup();
        }

        public void SetToolTip(ToolTip tip, string text)
        {
            tip.SetToolTip(_txt, text);
            tip.SetToolTip(_btn, text);
        }

        /// <summary>Re-shows the filtered suggestions (used when the list finished loading in the background).</summary>
        public void RefreshSuggestions()
        {
            if (_txt.Focused || _drop.Visible)
                ShowFiltered(_lastShowAll);
        }

        protected override void OnResize(EventArgs eventargs)
        {
            base.OnResize(eventargs);
            // OnResize fires from the constructor (Size = ...) before _txt/_btn exist
            if (_txt == null || _btn == null) return;
            int buttonWidth = 20;
            _btn.SetBounds(Width - buttonWidth - 1, 1, buttonWidth, Math.Max(Height - 2, 4));
            int textHeight = _txt.PreferredHeight;
            _txt.SetBounds(5, Math.Max((Height - textHeight) / 2, 0), Math.Max(Width - buttonWidth - 8, 10), textHeight);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(_txt.Focused ? Theme.Accent : Theme.Border))
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { _watch.Stop(); _watch.Dispose(); } catch { }
                try { _drop.Dispose(); } catch { }
                try { _headerFont.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }

        // Keys are handled on the text box itself so they also work in a modeless window next to Revit.
        private void OnTextKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Down:
                    if (!_drop.Visible)
                    {
                        ShowFiltered(true);
                        if (_drop.Visible && _list.SelectedIndex < 0) MoveSelection(1);
                    }
                    else
                    {
                        MoveSelection(1);
                    }
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    break;

                case Keys.Up:
                    if (_drop.Visible)
                    {
                        MoveSelection(-1);
                        e.Handled = true;
                        e.SuppressKeyPress = true;
                    }
                    break;

                case Keys.Enter:
                    if (_drop.Visible)
                    {
                        // Only a suggestion picked with the arrow keys is committed; otherwise keep the typed text.
                        if (_list.SelectedIndex >= 0) Commit(_list.SelectedIndex);
                        else HidePopup();
                        e.Handled = true;
                        e.SuppressKeyPress = true;
                    }
                    break;

                case Keys.Escape:
                    if (_drop.Visible)
                    {
                        HidePopup();
                        e.Handled = true;
                        e.SuppressKeyPress = true;
                    }
                    break;
            }
        }

        private void MoveSelection(int direction)
        {
            int i = _list.SelectedIndex;
            do { i += direction; }
            while (i >= 0 && i < _shown.Count && _shown[i].IsHeader);
            if (i < 0 || i >= _shown.Count) return;
            _list.SelectedIndex = i;
        }

        private void Commit(int index)
        {
            if (index < 0 || index >= _shown.Count || _shown[index].IsHeader) return;
            string value = _shown[index].Text;
            HidePopup();
            _suppress = true;
            try
            {
                _txt.Text = value;
                _txt.SelectionStart = _txt.TextLength;
            }
            finally { _suppress = false; }
            _txt.Focus();
        }

        private void HidePopup()
        {
            _hot = -1;
            _watch.Stop();
            if (_drop.Visible)
                _drop.Close();
        }

        private void ShowFiltered(bool showAll)
        {
            _lastShowAll = showAll;
            IReadOnlyList<SuggestItem> source = ItemsProvider?.Invoke();
            if (source == null || source.Count == 0)
            {
                HidePopup();
                return;
            }

            string[] terms = showAll
                ? Array.Empty<string>()
                : TextTools.Normalize(_txt.Text).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

            var shown = new List<SuggestItem>();
            SuggestItem pendingHeader = null;
            int matches = 0;
            foreach (var item in source)
            {
                if (item.IsHeader)
                {
                    pendingHeader = item;
                    continue;
                }
                string haystack = TextTools.Normalize(item.Text + " " + item.Detail);
                if (!terms.All(t => haystack.Contains(t))) continue;
                if (pendingHeader != null)
                {
                    shown.Add(pendingHeader);
                    pendingHeader = null;
                }
                shown.Add(item);
                matches++;
            }

            if (matches == 0)
            {
                HidePopup();
                return;
            }

            _shown = shown;
            _hot = -1;
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var item in shown) _list.Items.Add(item);
            _list.EndUpdate();

            int width = Width;
            foreach (var item in shown)
                width = Math.Max(width, TextRenderer.MeasureText(item.Display, _list.Font).Width + 36);
            width = Math.Min(width, 560);

            int totalHeight = shown.Sum(i => i.IsHeader ? HeaderHeight : RowHeight);
            int height = Math.Min(totalHeight, MaxPopupHeight) + 2;
            _list.Size = new Size(width, height);
            _host.Size = _list.Size;

            if (showAll)
            {
                int exact = shown.FindIndex(x => !x.IsHeader && string.Equals(x.Text, _txt.Text, StringComparison.OrdinalIgnoreCase));
                _list.SelectedIndex = exact;
            }
            else
            {
                _list.SelectedIndex = -1;
            }

            if (!_drop.Visible)
                _drop.Show(this, new DrawingPoint(0, Height));
            else
                _drop.PerformLayout();

            _watch.Start();
        }

        private void DrawListItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _shown.Count) return;
            var item = _shown[e.Index];
            bool highlighted = !item.IsHeader && (e.Index == _list.SelectedIndex || e.Index == _hot);
            var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

            using (var br = new SolidBrush(item.IsHeader ? Theme.Bg : highlighted ? Theme.Selection : Theme.Input))
                e.Graphics.FillRectangle(br, e.Bounds);

            if (item.IsHeader)
            {
                // Taller, clearly separated group header (e.g. "Type parameters")
                if (e.Index > 0)
                {
                    using (var pen = new Pen(Theme.Border))
                        e.Graphics.DrawLine(pen, e.Bounds.X, e.Bounds.Y, e.Bounds.Right, e.Bounds.Y);
                }
                using (var br = new SolidBrush(Theme.Accent))
                    e.Graphics.FillRectangle(br, e.Bounds.X, e.Bounds.Y + 4, 4, e.Bounds.Height - 8);
                TextRenderer.DrawText(e.Graphics, item.Text, _headerFont,
                    new Rectangle(e.Bounds.X + 12, e.Bounds.Y + 2, e.Bounds.Width - 12, e.Bounds.Height - 2),
                    Theme.Accent, flags);
                return;
            }

            if (highlighted)
            {
                using (var br = new SolidBrush(Theme.Accent))
                    e.Graphics.FillRectangle(br, e.Bounds.X, e.Bounds.Y, 3, e.Bounds.Height);
            }

            var textRect = new Rectangle(e.Bounds.X + 10, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, item.Text, _list.Font, textRect, Theme.Text, flags);

            if (!string.IsNullOrEmpty(item.Detail))
            {
                int used = TextRenderer.MeasureText(e.Graphics, item.Text, _list.Font, new Size(int.MaxValue, int.MaxValue), flags).Width;
                var detailRect = new Rectangle(textRect.X + used + 8, textRect.Y, Math.Max(textRect.Width - used - 8, 0), textRect.Height);
                TextRenderer.DrawText(e.Graphics, "·  " + item.Detail, _list.Font, detailRect, Theme.Muted, flags);
            }
        }
    }

    internal static class Ui
    {
        public static void SetupForm(Form form, string title, int width, int height)
        {
            form.Text = title;
            form.Size = new Size(width, height);
            form.StartPosition = FormStartPosition.CenterScreen;
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MaximizeBox = false;
            form.MinimizeBox = false;
            form.AutoScaleMode = AutoScaleMode.None;
            form.BackColor = Theme.Bg;
            form.ForeColor = Theme.Text;
            form.Font = new Font("Segoe UI", 9f);
            Theme.DarkTitleBar(form);
        }

        public static Label NewLabel(string text, int x, int y, int w, int h = 22, bool hint = false)
        {
            var lbl = new Label
            {
                AutoSize = false,
                Text = text,
                Location = new DrawingPoint(x, y),
                Size = new Size(w, h),
                ForeColor = hint ? Theme.Muted : Theme.Text,
                UseMnemonic = false
            };
            if (hint)
                lbl.Font = new Font("Segoe UI", 8.25f);
            return lbl;
        }

        public static Label MakeLabel(Control parent, string text, int x, int y, int w, int h = 22, bool hint = false)
        {
            var lbl = NewLabel(text, x, y, w, h, hint);
            parent?.Controls.Add(lbl);
            return lbl;
        }

        public static ComboBox MakeCombo(Control parent, int x, int y, int w, int dropWidth = 0)
        {
            var cbo = new ComboBox
            {
                Location = new DrawingPoint(x, y),
                Size = new Size(w, 24),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Theme.Input,
                ForeColor = Theme.Text,
                FlatStyle = FlatStyle.Flat
            };
            if (dropWidth > 0)
                cbo.DropDownWidth = dropWidth;
            parent?.Controls.Add(cbo);
            Theme.DarkNative(cbo, "DarkMode_CFD");
            return cbo;
        }

        public static Button MakeButton(Control parent, string text, int x, int y, int w, int h, bool primary = false)
        {
            var btn = new Button
            {
                Text = text,
                Location = new DrawingPoint(x, y),
                Size = new Size(w, h),
                FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Theme.AccentDim : Theme.Panel,
                ForeColor = Theme.Text,
                UseMnemonic = false
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = primary ? Theme.Accent : Theme.Border;
            btn.FlatAppearance.MouseOverBackColor = primary ? DrawingColor.FromArgb(48, 104, 72) : Theme.Hover;
            btn.FlatAppearance.MouseDownBackColor = Theme.Selection;
            parent?.Controls.Add(btn);
            return btn;
        }

        public static GroupBox MakeGroup(Control parent, string text, int x, int y, int w, int h)
        {
            var grp = new ThemedGroup
            {
                Text = text,
                Location = new DrawingPoint(x, y),
                Size = new Size(w, h),
                ForeColor = Theme.Text,
                BackColor = Theme.Bg
            };
            parent?.Controls.Add(grp);
            return grp;
        }

        public static TextBox MakeTextBox(Control parent, string text, int x, int y, int w)
        {
            var txt = new TextBox
            {
                Text = text,
                Location = new DrawingPoint(x, y),
                Size = new Size(w, 24),
                BackColor = Theme.Input,
                ForeColor = Theme.Text,
                BorderStyle = BorderStyle.FixedSingle
            };
            parent?.Controls.Add(txt);
            return txt;
        }

        public static SuggestBox MakeSuggest(Control parent, int x, int y, int w)
        {
            var box = new SuggestBox
            {
                Location = new DrawingPoint(x, y),
                Size = new Size(w, 24)
            };
            parent?.Controls.Add(box);
            return box;
        }

        public static ListBox MakeList(Control parent, int x, int y, int w, int h, string name)
        {
            var lst = new ListBox
            {
                Name = name,
                Location = new DrawingPoint(x, y),
                Size = new Size(w, h),
                BackColor = Theme.Input,
                ForeColor = Theme.Text,
                BorderStyle = BorderStyle.FixedSingle,
                HorizontalScrollbar = true,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 20,
                IntegralHeight = false
            };
            lst.DrawItem += (s, e) =>
            {
                if (e.Index < 0) return;
                var box = (ListBox)s;
                bool selected = (e.State & DrawItemState.Selected) != 0;
                using (var br = new SolidBrush(selected ? Theme.Selection : Theme.Input))
                    e.Graphics.FillRectangle(br, e.Bounds);
                TextRenderer.DrawText(e.Graphics, box.Items[e.Index].ToString(), box.Font,
                    new Rectangle(e.Bounds.X + 4, e.Bounds.Y, e.Bounds.Width - 4, e.Bounds.Height),
                    Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            };
            parent?.Controls.Add(lst);
            Theme.DarkNative(lst);
            return lst;
        }

        /// <summary>Single-row grid with equal columns that fills its cell.</summary>
        public static TableLayoutPanel MakeGrid(int columns)
        {
            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = columns,
                RowCount = 1,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                BackColor = Theme.Bg
            };
            for (int i = 0; i < columns; i++)
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            return grid;
        }

        public static Control FindControl(Control window, string name)
        {
            return window.Controls.Find(name, true)[0];
        }

        /// <summary>Clicking anywhere on the form (or its controls) raises that form above its sibling windows.</summary>
        public static void HookBringToFront(Form form)
        {
            void Hook(Control c)
            {
                c.MouseDown += (s, e) =>
                {
                    try { form.BringToFront(); } catch { }
                };
                foreach (Control child in c.Controls)
                    Hook(child);
            }
            Hook(form);
        }
    }

    /// <summary>Dark-themed replacement for MessageBox (same call shape).</summary>
    internal static class Msg
    {
        /// <summary>Dialog with custom-labelled, optionally coloured buttons. The first button is the default.</summary>
        public static DialogResult Choose(string text, string caption, MessageBoxIcon icon,
            params (string Text, DialogResult Result, DrawingColor? Back, DrawingColor? Border)[] buttons)
        {
            using (var form = new Form())
            {
                SetupForm(form, caption, 480, 200);
                form.TopMost = true;
                form.ShowInTaskbar = false;

                DrawingColor stripe =
                    icon == MessageBoxIcon.Warning ? Theme.Warning :
                    icon == MessageBoxIcon.Error ? Theme.DangerFg :
                    icon == MessageBoxIcon.Information ? Theme.Info :
                    icon == MessageBoxIcon.Question ? Theme.Accent :
                    Theme.Border;
                form.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 6, BackColor = stripe });

                int textWidth = 440;
                Size measured = TextRenderer.MeasureText(text ?? string.Empty, form.Font, new Size(textWidth, 0),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
                int textHeight = Math.Min(Math.Max(measured.Height, 20), 440);
                form.Controls.Add(NewLabel(text, 24, 18, textWidth, textHeight));

                int buttonWidth = 160;
                form.ClientSize = new Size(Math.Max(textWidth + 48, buttons.Length * (buttonWidth + 8) + 32), textHeight + 18 + 22 + 34 + 16);
                int buttonY = textHeight + 18 + 22;
                int x = form.ClientSize.Width - 16 - buttonWidth;
                Button first = null;
                Button cancel = null;
                for (int i = buttons.Length - 1; i >= 0; i--)
                {
                    var def = buttons[i];
                    var btn = MakeButton(form, def.Text, x, buttonY, buttonWidth, 32, i == 0);
                    btn.DialogResult = def.Result;
                    if (def.Back.HasValue)
                    {
                        btn.BackColor = def.Back.Value;
                        btn.FlatAppearance.MouseOverBackColor = ControlPaint.Light(def.Back.Value, 0.15f);
                    }
                    if (def.Border.HasValue)
                        btn.FlatAppearance.BorderColor = def.Border.Value;
                    if (i == 0) first = btn;
                    if (def.Result == DialogResult.Cancel) cancel = btn;
                    x -= buttonWidth + 8;
                }
                form.AcceptButton = first;
                form.CancelButton = cancel;
                return form.ShowDialog();
            }
        }

        public static DialogResult Show(string text, string caption,
            MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None)
        {
            using (var form = new Form())
            {
                SetupForm(form, caption, 480, 200);
                form.TopMost = true;
                form.ShowInTaskbar = false;

                DrawingColor stripe =
                    icon == MessageBoxIcon.Warning ? Theme.Warning :
                    icon == MessageBoxIcon.Error ? Theme.DangerFg :
                    icon == MessageBoxIcon.Information ? Theme.Info :
                    icon == MessageBoxIcon.Question ? Theme.Accent :
                    Theme.Border;
                form.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 6, BackColor = stripe });

                int textWidth = 440;
                Size measured = TextRenderer.MeasureText(text ?? string.Empty, form.Font, new Size(textWidth, 0),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
                int textHeight = Math.Min(Math.Max(measured.Height, 20), 440);

                var lbl = NewLabel(text, 24, 18, textWidth, textHeight);
                form.Controls.Add(lbl);

                var results = new List<(string Text, DialogResult Result)>();
                switch (buttons)
                {
                    case MessageBoxButtons.YesNo:
                        results.Add(("Yes", DialogResult.Yes));
                        results.Add(("No", DialogResult.No));
                        break;
                    case MessageBoxButtons.YesNoCancel:
                        results.Add(("Yes", DialogResult.Yes));
                        results.Add(("No", DialogResult.No));
                        results.Add(("Cancel", DialogResult.Cancel));
                        break;
                    case MessageBoxButtons.OKCancel:
                        results.Add(("OK", DialogResult.OK));
                        results.Add(("Cancel", DialogResult.Cancel));
                        break;
                    default:
                        results.Add(("OK", DialogResult.OK));
                        break;
                }

                form.ClientSize = new Size(textWidth + 24 + 24, textHeight + 18 + 22 + 34 + 16);
                int buttonY = textHeight + 18 + 22;
                int buttonWidth = 92;
                int x = form.ClientSize.Width - 16 - buttonWidth;
                Button first = null;
                Button cancel = null;
                foreach (var (label, result) in results.AsEnumerable().Reverse())
                {
                    var btn = MakeButton(form, label, x, buttonY, buttonWidth, 32, result == results[0].Result);
                    btn.DialogResult = result;
                    if (result == results[0].Result) first = btn;
                    if (result == DialogResult.Cancel || (cancel == null && result == DialogResult.No) ||
                        (results.Count == 1 && result == DialogResult.OK))
                        cancel = btn;
                    x -= buttonWidth + 8;
                }
                form.AcceptButton = first;
                form.CancelButton = cancel;
                return form.ShowDialog();
            }
        }
    }

    /// <summary>Runs queued actions inside a valid Revit API context (needed because the window is modeless).</summary>
    internal sealed class RevitActionHandler : IExternalEventHandler
    {
        private readonly Queue<Action> _queue = new Queue<Action>();

        public Action<bool> ContextChanged { get; set; }

        public void Enqueue(Action action)
        {
            lock (_queue) _queue.Enqueue(action);
        }

        public void Execute(UIApplication app)
        {
            ContextChanged?.Invoke(true);
            try
            {
                while (true)
                {
                    Action next;
                    lock (_queue)
                    {
                        if (_queue.Count == 0) break;
                        next = _queue.Dequeue();
                    }
                    try
                    {
                        next();
                    }
                    catch (Exception ex)
                    {
                        string where = ex.StackTrace ?? string.Empty;
                        if (where.Length > 1200) where = where.Substring(0, 1200);
                        Msg.Show(ex.GetType().Name + ": " + ex.Message + "\n\n" + where, "CAD to RVT - Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
            finally
            {
                ContextChanged?.Invoke(false);
            }
        }

        public string GetName() => "CAD to RVT";
    }

    internal sealed class CadToRvtApp
    {
        private readonly UIDocument _uidoc;
        private readonly Document _doc;
        private readonly IWin32Window _owner;

        // Hatch fill blocks in DWGs are skipped. The keywords include Spanish names because
        // those are the layer / pattern names that regional CAD files actually use.
        private static readonly string[] HatchKeywords = { "hatch", "sombreado", "patron", "pattern", "patt" };
        private const int MaxBlocks = 5;
        private const string UnusedText = "(Unused)";

        private static readonly string AppDataDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        // History file: next to CadToRvt.dll (one file, entries are keyed per project). AppData is only a fallback
        // when that folder is not writable, and the source of older history files.
        private static readonly string LegacyHistoryFile = Path.Combine(AppDataDir, "cadToRvtHistory.json");
        private static string HistoryFile = Path.Combine(
            Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppDataDir, "cadToRvtHistory.json");

        private const string HistoryFormPrefix = "cadToRvtHistoryWindow";
        private const string HistoryFormName = "cadToRvtHistoryWindow_v17";
        private const int TipDelayMs = 1200;

        // History JSON key suffixes. Older files used localized suffixes; they are migrated on load.
        private const string SymbolSuffix = "#types";
        private const string InstanceSuffix = "#instances";
        private const string RotationSuffix = "#rotations";
        private static readonly (string Legacy, string Current)[] LegacySuffixes =
        {
            ("#tipos", SymbolSuffix),
            ("#instancias", InstanceSuffix),
            ("#giros", RotationSuffix)
        };

        private static readonly int[] RotationSteps = { 0, 15, 30, 45, 60, 90, 180 };
        private static readonly double AngleTolerance = 0.05 * Math.PI / 180.0;
        private const double GridCell = 0.0328084;
        private const double PositionTolerance = 0.164; // 5 cm in feet

        private const int MaxScannedElements = 20000;
        private const int MaxModelValues = 300;

        private List<ImportInstance> _cads = new List<ImportInstance>();
        private List<FamilySymbol> _symbols = new List<FamilySymbol>();
        private List<Level> _levels = new List<Level>();
        private List<(string Name, XYZ Point)> _blocks = new List<(string, XYZ)>();
        private List<BlockRecord> _blockData = new List<BlockRecord>();
        private List<string> _names = new List<string>();

        private Dictionary<string, List<HistoryEntry>> _rotFull = new Dictionary<string, List<HistoryEntry>>();
        private Dictionary<string, string> _rotFilters = new Dictionary<string, string>();
        private Dictionary<string, List<string>> _rotNames = new Dictionary<string, List<string>>();
        private Dictionary<string, List<string>> _rotInfo = new Dictionary<string, List<string>>();
        private int _rotStep = 90;

        private Dictionary<string, List<object>> _listNames = new Dictionary<string, List<object>> { { "lstPending", new List<object>() } };
        private Dictionary<string, List<string>> _listInfo = new Dictionary<string, List<string>>();
        private readonly List<IDisposable> _tips = new List<IDisposable>();
        private HashSet<string> _usedBlocks = new HashSet<string>();
        private Dictionary<string, List<HistoryEntry>> _full = new Dictionary<string, List<HistoryEntry>>();
        private Dictionary<string, string> _filters = new Dictionary<string, string>();
        private bool _historyReady;
        private readonly Dictionary<long, HashSet<long>> _familyTypes = new Dictionary<long, HashSet<long>>();

        private readonly Dictionary<long, List<ParamInfo>> _paramCache = new Dictionary<long, List<ParamInfo>>();
        private readonly Dictionary<long, List<SuggestItem>> _paramItemCache = new Dictionary<long, List<SuggestItem>>();
        private readonly Dictionary<string, List<SuggestItem>> _valueCache = new Dictionary<string, List<SuggestItem>>();

        private string _diag = string.Empty;
        private int _mirroredPlaced;
        private List<(string BlockName, double Dist, double AngleDeg)> _offPlaced = new List<(string, double, double)>();

        // Modeless window support: Revit API calls triggered from the window run through an ExternalEvent
        private static CadToRvtApp _current;
        private ExternalEvent _exEvent;
        private RevitActionHandler _handler;
        private bool _inApiContext;
        private Form _mainForm;
        private Label _statusLabel;

        public CadToRvtApp(UIDocument uidoc)
        {
            _uidoc = uidoc;
            _doc = uidoc.Document;
            IntPtr revitWindow = IntPtr.Zero;
            try { revitWindow = uidoc.Application.MainWindowHandle; } catch { }
            _owner = revitWindow != IntPtr.Zero ? new WindowOwner(revitWindow) : null;
        }

        public void Run()
        {
            // Only one window at a time: bring the existing one to the front
            if (_current != null && _current._mainForm != null && !_current._mainForm.IsDisposed)
            {
                _current._mainForm.WindowState = FormWindowState.Normal;
                _current._mainForm.Activate();
                _current._mainForm.BringToFront();
                return;
            }

            CloseHistory();
            _handler = new RevitActionHandler { ContextChanged = value => _inApiContext = value };
            _exEvent = ExternalEvent.Create(_handler);
            _current = this;

            _inApiContext = true;
            try
            {
                _cads = GetCadInstances();
                _symbols = GetFamilySymbols();
                _levels = GetLevels();

                // The window is modeless: Run returns right after showing it, the command does not stay open.
                RunMain();
            }
            catch
            {
                Shutdown();
                throw;
            }
            finally
            {
                _inApiContext = false;
            }
        }

        /// <summary>Runs an action in a valid Revit API context (now if already inside one, otherwise through the ExternalEvent).</summary>
        private void Revit(Action action)
        {
            if (_inApiContext)
            {
                action();
                return;
            }
            if (_exEvent == null || _handler == null) return;
            _handler.Enqueue(action);
            _exEvent.Raise();
        }

        private void Shutdown()
        {
            try { CloseHistory(); } catch { }
            foreach (var d in _tips)
            {
                try { d.Dispose(); } catch { }
            }
            _tips.Clear();
            try { _exEvent?.Dispose(); } catch { }
            _exEvent = null;
            if (ReferenceEquals(_current, this)) _current = null;
        }

        // --------------------------------------------------------------------
        // Reading project data and DWG blocks
        // --------------------------------------------------------------------

        private List<ImportInstance> GetCadInstances()
        {
            return new FilteredElementCollector(_doc)
                .OfClass(typeof(ImportInstance))
                .Cast<ImportInstance>()
                .ToList();
        }

        private List<FamilySymbol> GetFamilySymbols()
        {
            return new FilteredElementCollector(_doc)
                .WhereElementIsElementType()
                .OfType<FamilySymbol>()
                .Where(s => s.Family.FamilyPlacementType == FamilyPlacementType.OneLevelBased)
                .OrderBy(s => s.Family.Name + ": " + s.Name, StringComparer.CurrentCulture)
                .ToList();
        }

        private List<Level> GetLevels()
        {
            return new FilteredElementCollector(_doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .ToList();
        }

        private (int CadIndex, int LevelIndex) GetDefaultIndices()
        {
            var view = _doc.ActiveView;
            int levelIndex = 0;
            if (view.GenLevel != null)
            {
                int idx = _levels.FindIndex(lv => lv.Id.Value == view.GenLevel.Id.Value);
                if (idx >= 0) levelIndex = idx;
            }

            var visible = new FilteredElementCollector(_doc, view.Id)
                .OfClass(typeof(ImportInstance))
                .Cast<ImportInstance>()
                .OrderBy(c => c.OwnerViewId.Value != view.Id.Value ? 1 : 0)
                .ToList();

            int cadIndex = 0;
            if (visible.Count > 0)
            {
                int idx = _cads.FindIndex(c => c.Id.Value == visible[0].Id.Value);
                if (idx >= 0) cadIndex = idx;
            }

            return (cadIndex, levelIndex);
        }

        private List<BlockRecord> ReadBlocks(ImportInstance cad)
        {
            var opts = new Options
            {
                ComputeReferences = false,
                IncludeNonVisibleObjects = true
            };

            var blocks = new List<BlockRecord>();
            var geom = cad.get_Geometry(opts);
            if (geom == null) return blocks;

            foreach (GeometryObject top in geom)
            {
                if (top is GeometryInstance topInst)
                {
                    foreach (GeometryObject obj in topInst.GetSymbolGeometry())
                    {
                        if (obj is GeometryInstance innerInst)
                        {
                            var symbolType = _doc.GetElement(innerInst.GetSymbolGeometryId().SymbolId);
                            if (symbolType == null) continue;
                            string name = symbolType.Name ?? string.Empty;
                            string lower = name.ToLowerInvariant();
                            if (HatchKeywords.Any(k => lower.Contains(k)))
                                continue;

                            int dwgIdx = name.IndexOf(".dwg.", StringComparison.Ordinal);
                            string cleanName = dwgIdx >= 0 ? name.Substring(dwgIdx + 5) : name;

                            XYZ point = topInst.Transform.OfPoint(innerInst.Transform.Origin);
                            Transform full = topInst.Transform.Multiply(innerInst.Transform);
                            double angle = Math.Atan2(full.BasisX.Y, full.BasisX.X);

                            blocks.Add(new BlockRecord
                            {
                                Name = cleanName,
                                Point = point,
                                Angle = angle,
                                Mirrored = full.Determinant < 0
                            });
                        }
                    }
                }
            }

            return blocks;
        }

        private void LoadCadBlocks(int cadIndex)
        {
            _blockData = ReadBlocks(_cads[cadIndex]);
            _blocks = _blockData.Select(b => (b.Name, b.Point)).ToList();
            _names = _blocks.Select(b => b.Name).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        private List<XYZ> PointsOf(string blockName)
        {
            return _blocks.Where(b => b.Name == blockName).Select(b => b.Point).ToList();
        }

        private List<(double Angle, bool Mirrored)> AnglesOf(string blockName)
        {
            return _blockData.Where(b => b.Name == blockName).Select(b => (b.Angle, b.Mirrored)).ToList();
        }

        // --------------------------------------------------------------------
        // Parameters and family placement
        // --------------------------------------------------------------------

        private (List<(string Name, string Value)> Pairs, string Error) ReadParamPairs(
            IEnumerable<(string NameText, string ValueText)> entries, string prefix = "")
        {
            var pairs = new List<(string, string)>();
            int index = 1;
            foreach (var (nameText, valueText) in entries)
            {
                string name = (nameText ?? string.Empty).Trim();
                string value = (valueText ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(name) && string.IsNullOrEmpty(value))
                    return (null, $"{prefix}Value {index} is missing for parameter '{name}'.");
                if (!string.IsNullOrEmpty(value) && string.IsNullOrEmpty(name))
                    return (null, $"{prefix}You entered Value {index} but no parameter name in Instance {index}.");
                if (!string.IsNullOrEmpty(name))
                    pairs.Add((name, value));
                index++;
            }
            return (pairs, null);
        }

        private double ToNumber(string valueText, string paramName)
        {
            string normalized = valueText.Replace(",", ".");
            if (double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out double result))
                return result;
            throw new Exception($"The value '{valueText}' of parameter '{paramName}' must be a number.");
        }

        private void SetParameterValue(FamilyInstance instance, string paramName, string valueText)
        {
            Parameter p = instance.LookupParameter(paramName);
            if (p == null)
                p = _doc.GetElement(instance.GetTypeId())?.LookupParameter(paramName);

            if (p == null || p.IsReadOnly)
                throw new Exception($"Parameter '{paramName}' does not exist or is read-only (neither on the instance nor on the type).");

            StorageType storage = p.StorageType;
            if (storage == StorageType.String)
            {
                p.Set(valueText);
            }
            else if (storage == StorageType.Integer)
            {
                string flag = valueText.ToLowerInvariant();
                // "si"/"sí" are accepted as "yes" for users typing in Spanish.
                if (flag == "yes" || flag == "si" || flag == "sí" || flag == "true")
                    p.Set(1);
                else if (flag == "no" || flag == "false")
                    p.Set(0);
                else
                    p.Set((int)Math.Round(ToNumber(valueText, paramName)));
            }
            else if (storage == StorageType.Double)
            {
                double number = ToNumber(valueText, paramName);
                if (p.Definition.GetDataType().Equals(SpecTypeId.Length))
                    p.Set(UnitUtils.ConvertToInternalUnits(number, UnitTypeId.Meters));
                else if (!p.SetValueString(valueText))
                    throw new Exception($"Could not assign '{valueText}' to parameter '{paramName}'.");
            }
            else
            {
                throw new Exception($"Parameter '{paramName}' has a type that this tool cannot modify.");
            }
        }

        private void ResetElevation(FamilyInstance instance)
        {
            Parameter p = instance.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM);
            if (p != null && !p.IsReadOnly)
                p.Set(0.0);
        }

        private List<(string BlockName, double Dist, double AngleDeg)> VerifyPlacement(
            List<(string BlockName, FamilyInstance Instance, XYZ Point, double Target)> targets)
        {
            var off = new List<(string, double, double)>();
            foreach (var (blockName, instance, point, target) in targets)
            {
                var loc = instance.Location as LocationPoint;
                if (loc == null) continue;

                double dist = Math.Sqrt(Math.Pow(loc.Point.X - point.X, 2) + Math.Pow(loc.Point.Y - point.Y, 2));
                if (dist > PositionTolerance)
                {
                    ElementTransformUtils.MoveElement(_doc, instance.Id, new XYZ(point.X - loc.Point.X, point.Y - loc.Point.Y, 0));
                    _doc.Regenerate();
                    loc = instance.Location as LocationPoint;
                    dist = Math.Sqrt(Math.Pow(loc.Point.X - point.X, 2) + Math.Pow(loc.Point.Y - point.Y, 2));
                }

                if (Math.Abs(NormalizeAngle(loc.Rotation - target)) > AngleTolerance * 10)
                {
                    RotateInstanceTo(instance, target);
                    _doc.Regenerate();
                    loc = instance.Location as LocationPoint;
                }

                double angleError = Math.Abs(NormalizeAngle(loc.Rotation - target));
                if (dist > PositionTolerance || angleError > AngleTolerance * 10)
                    off.Add((blockName, dist, angleError * 180.0 / Math.PI));
            }
            return off;
        }

        private List<(string BlockName, FamilyInstance Instance)> PlaceFamilies(List<PlacementJob> jobs, Level level)
        {
            var placed = new List<(string, FamilyInstance)>();
            var targets = new List<(string, FamilyInstance, XYZ, double)>();
            _mirroredPlaced = 0;
            _offPlaced = new List<(string, double, double)>();
            var rotations = LoadRotations();

            using (var t = new Transaction(_doc, "CAD to RVT - Place families"))
            {
                t.Start();
                try
                {
                    foreach (var job in jobs)
                    {
                        if (!job.Symbol.IsActive)
                            job.Symbol.Activate();
                    }
                    _doc.Regenerate();

                    foreach (var job in jobs)
                    {
                        var angles = AnglesOf(job.BlockName);
                        double delta = rotations.TryGetValue(job.BlockName, out double d) ? d : 0.0;

                        for (int i = 0; i < job.Points.Count; i++)
                        {
                            XYZ p = job.Points[i];
                            XYZ location = new XYZ(p.X, p.Y, level.Elevation);
                            FamilyInstance instance = _doc.Create.NewFamilyInstance(location, job.Symbol, level, StructuralType.NonStructural);
                            ResetElevation(instance);

                            if (i < angles.Count)
                            {
                                double target = NormalizeAngle(angles[i].Angle + delta);
                                if (Math.Abs(target) > 1e-9)
                                {
                                    Line axis = Line.CreateBound(location, new XYZ(location.X, location.Y, location.Z + 1.0));
                                    ElementTransformUtils.RotateElement(_doc, instance.Id, axis, target);
                                }
                                targets.Add((job.BlockName, instance, location, target));
                                if (angles[i].Mirrored)
                                    _mirroredPlaced++;
                            }

                            foreach (var (paramName, valueText) in job.ParamPairs)
                                SetParameterValue(instance, paramName, valueText);

                            placed.Add((job.BlockName, instance));
                        }
                    }

                    _doc.Regenerate();
                    _offPlaced = VerifyPlacement(targets);
                    t.Commit();
                }
                catch
                {
                    if (t.HasStarted()) t.RollBack();
                    throw;
                }
            }

            return placed;
        }

        /// <summary>Zooms the active view to the last family placed and selects it, so the user sees it landed.</summary>
        private void ZoomToLastPlaced(List<(string BlockName, FamilyInstance Instance)> placed)
        {
            if (placed == null || placed.Count == 0) return;
            FamilyInstance last = placed[placed.Count - 1].Instance;
            try
            {
                Autodesk.Revit.DB.View view = _doc.ActiveView;
                BoundingBoxXYZ box = last.get_BoundingBox(view) ?? last.get_BoundingBox(null);
                if (box != null)
                {
                    double cx = (box.Min.X + box.Max.X) / 2.0;
                    double cy = (box.Min.Y + box.Max.Y) / 2.0;
                    double half = Math.Max(Math.Max(box.Max.X - box.Min.X, box.Max.Y - box.Min.Y), 2.0) * 3.0;
                    foreach (UIView uiView in _uidoc.GetOpenUIViews())
                    {
                        if (uiView.ViewId.Value == view.Id.Value)
                        {
                            uiView.ZoomAndCenterRectangle(new XYZ(cx - half, cy - half, box.Min.Z), new XYZ(cx + half, cy + half, box.Min.Z));
                            break;
                        }
                    }
                }
                _uidoc.Selection.SetElementIds(new List<ElementId> { last.Id });
                _uidoc.RefreshActiveView();
            }
            catch
            {
                try { _uidoc.ShowElements(last.Id); } catch { }
            }
        }

        private static void Warn(string message, string title = "Missing data")
        {
            Msg.Show(message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private bool AskDuplicate(string blockName, string familyName, int occupied, int total, string levelName)
        {
            using (var form = new Form())
            {
                SetupForm(form, "Block already placed", 560, 260);
                form.TopMost = true;
                form.ShowInTaskbar = false;
                var lbl = MakeLabel(
                    form,
                    $"Block '{blockName}' already has {occupied} of {total} points with family '{familyName}' on level '{levelName}'.\n\nPlace anyway: place it again (duplicates will be created).\nSkip: do not place this block.",
                    20, 15, 510, 135);
                lbl.ForeColor = Theme.Text;

                var btnAccept = MakeButton(form, "Place anyway", 20, 160, 250, 42, true);
                btnAccept.DialogResult = DialogResult.OK;
                var btnIgnore = MakeButton(form, "Skip", 285, 160, 245, 42);
                btnIgnore.DialogResult = DialogResult.Ignore;
                form.AcceptButton = btnIgnore;

                return form.ShowDialog() == DialogResult.OK;
            }
        }

        private List<PlacementJob> KeepConfirmed(List<PlacementJob> jobs, Level level)
        {
            var grid = BuildInstanceGrid(level, new HashSet<long>(jobs.Select(j => j.Symbol.Family.Id.Value)));
            var records = GetStringListMap(LoadHistoryData(), ProjectKey() + InstanceSuffix);
            var kept = new List<PlacementJob>();

            foreach (var job in jobs)
            {
                int occupied = job.Points.Count(p => HasInstanceNear(grid, job.Symbol.Family.Id.Value, p));
                var typeIds = FamilyTypeIds(job.Symbol.Family.Id.Value);
                int aliveCount = RecordedAlive(records, job.BlockName, level).Count(el => typeIds.Contains(el.GetTypeId().Value));
                occupied = Math.Max(occupied, Math.Min(aliveCount, job.Points.Count));

                if (occupied == 0 || AskDuplicate(job.BlockName, job.Symbol.Family.Name, occupied, job.Points.Count, level.Name))
                    kept.Add(job);
            }

            return kept;
        }

        private void RunJobs(List<PlacementJob> jobs, Level level, Label statusLabel, Action onDone)
        {
            try
            {
                jobs = KeepConfirmed(jobs, level);
                if (jobs.Count == 0)
                {
                    statusLabel.Text = "Nothing was placed: the blocks that already had the family were skipped.";
                    return;
                }

                var placed = PlaceFamilies(jobs, level);
                SaveBlockFamilies(jobs.Select(j => (j.BlockName, j.Symbol)), placed);
                _valueCache.Clear();
                ZoomToLastPlaced(placed);

                string msg = $"Placed {placed.Count} instances on level '{level.Name}', rotated to their block angle.";
                if (_offPlaced.Count > 0)
                {
                    var lines = _offPlaced.Take(15).Select(x => $"  {x.BlockName}: {x.Dist * 0.3048:F2} m from the point, angle off by {x.AngleDeg:F1}°");
                    msg += $"\n\nWarning: {_offPlaced.Count} families are not at their point or angle even after correction:\n" + string.Join("\n", lines);
                }
                if (_mirroredPlaced > 0)
                {
                    msg += $"\n\nReview: {_mirroredPlaced} were mirrored in the CAD. They were placed using the angle read, but their orientation or shape may be flipped.";
                }

                statusLabel.Text = $"Placed {placed.Count} instances on level '{level.Name}'. Zoomed to the last one placed." + (LastHistoryError != null ? "  (History could not be saved to disk.)" : "");
                onDone?.Invoke();
                // No dialog on success so the model stays free to inspect; only warnings interrupt.
                if (_offPlaced.Count > 0 || _mirroredPlaced > 0)
                    Msg.Show(msg, "Review placement", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                statusLabel.Text = "Error while placing families. No instance was created.";
                Msg.Show(ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // --------------------------------------------------------------------
        // Parameter and value suggestions (Instance 1/2 and Value 1/2 dropdowns)
        // --------------------------------------------------------------------

        private static bool IsLength(ForgeTypeId dataType) => dataType != null && dataType.Equals(SpecTypeId.Length);
        private static bool IsYesNo(ForgeTypeId dataType) => dataType != null && dataType.Equals(SpecTypeId.Boolean.YesNo);

        private static string TypeLabel(ParamInfo info)
        {
            switch (info.Storage)
            {
                case StorageType.String: return "Text";
                case StorageType.Integer: return IsYesNo(info.DataType) ? "Yes/No" : "Integer";
                case StorageType.Double: return IsLength(info.DataType) ? "Length (m)" : "Number";
                default: return string.Empty;
            }
        }

        /// <summary>Text for a parameter value in the same form the placement logic accepts it back.</summary>
        private static string EditableValueText(Parameter p)
        {
            try
            {
                ForgeTypeId dataType = null;
                try { dataType = p.Definition.GetDataType(); } catch { }

                switch (p.StorageType)
                {
                    case StorageType.String:
                        return p.AsString() ?? string.Empty;
                    case StorageType.Integer:
                        if (IsYesNo(dataType)) return p.AsInteger() != 0 ? "Yes" : "No";
                        return p.AsInteger().ToString(CultureInfo.InvariantCulture);
                    case StorageType.Double:
                        if (IsLength(dataType))
                        {
                            double meters = Math.Round(UnitUtils.ConvertFromInternalUnits(p.AsDouble(), UnitTypeId.Meters), 4);
                            return meters.ToString(CultureInfo.InvariantCulture);
                        }
                        return p.AsValueString() ?? p.AsDouble().ToString(CultureInfo.InvariantCulture);
                    default:
                        return string.Empty;
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void AddIfEditable(List<ParamInfo> list, HashSet<string> names, Parameter p, bool isInstance)
        {
            if (p == null || p.IsReadOnly || p.Definition == null) return;
            if (p.StorageType != StorageType.String && p.StorageType != StorageType.Integer && p.StorageType != StorageType.Double)
                return;

            if (p.Definition is InternalDefinition internalDef &&
                (internalDef.BuiltInParameter == BuiltInParameter.ALL_MODEL_TYPE_NAME ||
                 internalDef.BuiltInParameter == BuiltInParameter.SYMBOL_NAME_PARAM))
                return;

            // The placement logic looks the name up on the instance first, so a type parameter that
            // shares its name with an instance parameter could never be reached: skip it.
            string name = p.Definition.Name;
            // Skip numbered helper parameters such as "1", "2", "3"
            if (name.Length > 0 && name.All(char.IsDigit)) return;
            if (!names.Add(name)) return;

            ForgeTypeId dataType = null;
            try { dataType = p.Definition.GetDataType(); } catch { }

            list.Add(new ParamInfo
            {
                Name = name,
                IsInstance = isInstance,
                Storage = p.StorageType,
                DataType = dataType,
                CurrentValue = EditableValueText(p)
            });
        }

        /// <summary>
        /// Editable instance parameters (read from a temporary instance that is rolled back)
        /// followed by editable type parameters.
        /// </summary>
        private List<ParamInfo> GetEditableParameters(FamilySymbol symbol, Level level)
        {
            long key = symbol.Id.Value;
            if (_paramCache.TryGetValue(key, out var cached)) return cached;
            if (level == null) throw new InvalidOperationException("The project has no levels.");

            var result = new List<ParamInfo>();
            var names = new HashSet<string>();

            using (var t = new Transaction(_doc, "CAD to RVT - Read parameters"))
            {
                t.Start();
                try
                {
                    if (!symbol.IsActive)
                        symbol.Activate();
                    _doc.Regenerate();

                    try
                    {
                        var instance = _doc.Create.NewFamilyInstance(new XYZ(0, 0, level.Elevation), symbol, level, StructuralType.NonStructural);
                        ResetElevation(instance);
                        foreach (Parameter p in instance.Parameters)
                            AddIfEditable(result, names, p, true);
                    }
                    catch
                    {
                        // The family could not be instantiated: offer its type parameters only.
                    }

                    foreach (Parameter p in symbol.Parameters)
                        AddIfEditable(result, names, p, false);
                }
                finally
                {
                    if (t.HasStarted()) t.RollBack();
                }
            }

            _paramCache[key] = result;
            return result;
        }

        private bool TryGetParamItems(FamilySymbol symbol, out IReadOnlyList<SuggestItem> items)
        {
            if (_paramItemCache.TryGetValue(symbol.Id.Value, out var list))
            {
                items = list;
                return true;
            }
            items = null;
            return false;
        }

        private static string ValueCacheKey(FamilySymbol symbol, string paramName)
        {
            return symbol.Id.Value.ToString(CultureInfo.InvariantCulture) + "|" + paramName;
        }

        private bool TryGetValueItems(FamilySymbol symbol, string paramName, out IReadOnlyList<SuggestItem> items)
        {
            if (_valueCache.TryGetValue(ValueCacheKey(symbol, paramName), out var list))
            {
                items = list;
                return true;
            }
            items = null;
            return false;
        }

        private IReadOnlyList<SuggestItem> BuildParamItems(FamilySymbol symbol, Level level)
        {
            long key = symbol.Id.Value;
            if (_paramItemCache.TryGetValue(key, out var cached)) return cached;

            var infos = GetEditableParameters(symbol, level);
            var items = new List<SuggestItem>();

            var instanceParams = infos.Where(p => p.IsInstance).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var typeParams = infos.Where(p => !p.IsInstance).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

            // Instance parameters come first with no header; type parameters follow under a clear header
            items.AddRange(instanceParams.Select(p => new SuggestItem { Text = p.Name, Detail = TypeLabel(p) }));
            if (typeParams.Count > 0)
            {
                items.Add(new SuggestItem { Text = $"Type parameters ({typeParams.Count})", IsHeader = true });
                items.AddRange(typeParams.Select(p => new SuggestItem { Text = p.Name, Detail = TypeLabel(p) }));
            }

            _paramItemCache[key] = items;
            return items;
        }

        private string GlobalValueText(ParameterValue value, ParamInfo info)
        {
            switch (value)
            {
                case StringParameterValue sv:
                    return sv.Value;
                case IntegerParameterValue iv:
                    return IsYesNo(info.DataType) ? (iv.Value != 0 ? "Yes" : "No") : iv.Value.ToString(CultureInfo.InvariantCulture);
                case DoubleParameterValue dv:
                    if (IsLength(info.DataType))
                        return Math.Round(UnitUtils.ConvertFromInternalUnits(dv.Value, UnitTypeId.Meters), 4).ToString(CultureInfo.InvariantCulture);
                    try { return UnitFormatUtils.Format(_doc.GetUnits(), info.DataType, dv.Value, true); }
                    catch { return dv.Value.ToString(CultureInfo.InvariantCulture); }
                default:
                    return string.Empty;
            }
        }

        private void AddGlobalValues(ParamInfo info, Action<string, string> add)
        {
            IEnumerable<ElementId> ids;
            try { ids = GlobalParametersManager.GetAllGlobalParameters(_doc); }
            catch { return; }

            foreach (ElementId id in ids)
            {
                var gp = _doc.GetElement(id) as GlobalParameter;
                if (gp == null) continue;
                try
                {
                    if (!gp.GetDefinition().GetDataType().Equals(info.DataType)) continue;
                    add(GlobalValueText(gp.GetValue(), info), "global: " + gp.Name);
                }
                catch { }
            }
        }

        /// <summary>
        /// Suggestions for a value: the current value on the instance/type, compatible global parameters,
        /// then distinct values already used in the model for that parameter name.
        /// </summary>
        private IReadOnlyList<SuggestItem> BuildValueItems(FamilySymbol symbol, Level level, string paramName)
        {
            string cacheKey = ValueCacheKey(symbol, paramName);
            if (_valueCache.TryGetValue(cacheKey, out var cached)) return cached;

            var items = new List<SuggestItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string text, string detail)
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                if (seen.Add(text)) items.Add(new SuggestItem { Text = text, Detail = detail });
            }

            ParamInfo info = GetEditableParameters(symbol, level).FirstOrDefault(p => p.Name == paramName);

            if (info != null)
            {
                Add(info.CurrentValue, "current value");
                if (IsYesNo(info.DataType))
                {
                    Add("Yes", "Yes/No");
                    Add("No", "Yes/No");
                }
                if (info.DataType != null)
                    AddGlobalValues(info, Add);
            }

            Category category = symbol.Category;
            if (category != null)
            {
                var filter = new ElementCategoryFilter(category.Id);
                var usedValues = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                long familyId = symbol.Family.Id.Value;
                int scanned = 0;

                void Record(string value, bool sameFamily)
                {
                    if (string.IsNullOrWhiteSpace(value)) return;
                    usedValues[value] = usedValues.TryGetValue(value, out bool previous) ? previous || sameFamily : sameFamily;
                }

                if (info == null || info.IsInstance)
                {
                    foreach (FamilyInstance fi in new FilteredElementCollector(_doc).OfClass(typeof(FamilyInstance)).WherePasses(filter))
                    {
                        if (++scanned > MaxScannedElements || usedValues.Count >= MaxModelValues) break;
                        Parameter p = fi.LookupParameter(paramName);
                        if (p == null || !p.HasValue || p.IsReadOnly) continue;
                        Record(EditableValueText(p), fi.Symbol != null && fi.Symbol.Family.Id.Value == familyId);
                    }
                }

                if (info == null || !info.IsInstance)
                {
                    foreach (FamilySymbol fs in new FilteredElementCollector(_doc).OfClass(typeof(FamilySymbol)).WherePasses(filter))
                    {
                        if (++scanned > MaxScannedElements || usedValues.Count >= MaxModelValues) break;
                        Parameter p = fs.LookupParameter(paramName);
                        if (p == null || !p.HasValue || p.IsReadOnly) continue;
                        Record(EditableValueText(p), fs.Family.Id.Value == familyId);
                    }
                }

                foreach (var kv in usedValues.OrderByDescending(k => k.Value).ThenBy(k => k.Key, StringComparer.CurrentCultureIgnoreCase))
                    Add(kv.Key, kv.Value ? "used in this family" : "used in model");
            }

            _valueCache[cacheKey] = items;
            return items;
        }

        // --------------------------------------------------------------------
        // UI builders that need instance state
        // --------------------------------------------------------------------

        private ToolTip NewTip()
        {
            var tip = new ToolTip
            {
                InitialDelay = TipDelayMs,
                AutoPopDelay = 30000,
                ReshowDelay = TipDelayMs,
                ShowAlways = true
            };
            _tips.Add(tip);
            return tip;
        }

        private static void AttachComboTip(ComboBox cbo, ToolTip tip)
        {
            cbo.SelectedIndexChanged += (s, e) => tip.SetToolTip(cbo, cbo.Text);
            tip.SetToolTip(cbo, cbo.Text);
        }

        private void AttachListTip(ListBox lst, ToolTip tip, Func<int, string> textAt)
        {
            int lastIndex = -1;
            int lastX = 0;
            int lastY = 0;
            var timer = new WinFormsTimer { Interval = TipDelayMs };
            _tips.Add(timer);

            timer.Tick += (s, e) =>
            {
                timer.Stop();
                string text = textAt(lastIndex);
                if (!string.IsNullOrEmpty(text))
                    tip.Show(text, lst, lastX + 16, lastY + 20, 30000);
            };

            lst.MouseMove += (s, e) =>
            {
                lastX = e.X;
                lastY = e.Y;
                int index = lst.IndexFromPoint(e.Location);
                if (index == lastIndex) return;
                lastIndex = index;
                timer.Stop();
                tip.Hide(lst);
                if (index >= 0)
                    timer.Start();
            };

            lst.MouseLeave += (s, e) =>
            {
                lastIndex = -1;
                timer.Stop();
                tip.Hide(lst);
            };
        }

        private void FillCadCombo(ComboBox cbo)
        {
            foreach (var cad in _cads)
                cbo.Items.Add($"{cad.Category.Name} [{cad.Id.Value}]");
        }

        private void FillFamilyCombo(ComboBox cbo)
        {
            foreach (var s in _symbols)
                cbo.Items.Add($"{s.Family.Name}: {s.Name}");
        }

        private void FillLevelCombo(ComboBox cbo)
        {
            foreach (var lv in _levels)
                cbo.Items.Add(lv.Name);
        }

        // --------------------------------------------------------------------
        // JSON history and revert
        // --------------------------------------------------------------------

        private string ProjectKey()
        {
            return !string.IsNullOrEmpty(_doc.PathName) ? _doc.PathName : _doc.Title;
        }

        // The history lives in memory for the whole Revit session and is written through to disk on every change.
        private static JsonObject _historyMemory;
        public static string LastHistoryError;

        private static JsonObject LoadHistoryData()
        {
            if (_historyMemory != null) return _historyMemory;

            JsonObject data = new JsonObject();
            string source = File.Exists(HistoryFile) ? HistoryFile : (File.Exists(LegacyHistoryFile) ? LegacyHistoryFile : null);
            if (source != null)
            {
                try
                {
                    string json = File.ReadAllText(source, Encoding.UTF8);
                    data = JsonNode.Parse(json) as JsonObject ?? new JsonObject();
                }
                catch (Exception ex)
                {
                    // Keep a copy of the unreadable file instead of silently overwriting it
                    LastHistoryError = "Could not read " + source + ": " + ex.Message;
                    try { File.Copy(source, source + ".bak", true); } catch { }
                    data = new JsonObject();
                }
            }
            MigrateLegacyKeys(data);
            _historyMemory = data;
            return data;
        }

        /// <summary>Renames keys written by older versions (localized suffixes) to the English suffixes.</summary>
        private static void MigrateLegacyKeys(JsonObject data)
        {
            foreach (var (legacy, current) in LegacySuffixes)
            {
                var keys = data.Select(kv => kv.Key).Where(k => k.EndsWith(legacy, StringComparison.Ordinal)).ToList();
                foreach (string key in keys)
                {
                    string newKey = key.Substring(0, key.Length - legacy.Length) + current;
                    JsonNode node = data[key];
                    data.Remove(key);
                    if (!data.ContainsKey(newKey))
                        data[newKey] = node;
                }
            }
        }

        private static void WriteHistoryData(JsonObject data)
        {
            _historyMemory = data;
            string error = null;
            foreach (string path in new[] { HistoryFile, LegacyHistoryFile })
            {
                try
                {
                    using (var stream = new MemoryStream())
                    {
                        var options = new JsonWriterOptions
                        {
                            Indented = true,
                            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                        };
                        using (var writer = new Utf8JsonWriter(stream, options))
                            data.WriteTo(writer);
                        File.WriteAllBytes(path, stream.ToArray());
                    }
                    HistoryFile = path; // keep using the location that worked
                    LastHistoryError = null;
                    return;
                }
                catch (Exception ex)
                {
                    error = "Could not write " + path + ": " + ex.Message;
                }
            }
            LastHistoryError = error;
        }

        private static JsonObject GetOrCreateObject(JsonObject root, string key)
        {
            if (root[key] is JsonObject obj)
                return obj;
            obj = new JsonObject();
            root[key] = obj;
            return obj;
        }

        private static Dictionary<string, string> GetStringMap(JsonObject root, string key)
        {
            var result = new Dictionary<string, string>();
            if (root[key] is JsonObject obj)
            {
                foreach (var kv in obj)
                {
                    if (kv.Value != null)
                        result[kv.Key] = kv.Value.GetValue<string>();
                }
            }
            return result;
        }

        private static Dictionary<string, List<string>> GetStringListMap(JsonObject root, string key)
        {
            var result = new Dictionary<string, List<string>>();
            if (root[key] is JsonObject obj)
            {
                foreach (var kv in obj)
                {
                    if (kv.Value is JsonArray arr)
                        result[kv.Key] = arr.Where(x => x != null).Select(x => x.GetValue<string>()).ToList();
                }
            }
            return result;
        }

        private void SaveBlockFamilies(IEnumerable<(string BlockName, FamilySymbol Symbol)> entries, IEnumerable<(string BlockName, FamilyInstance Instance)> placed)
        {
            var data = LoadHistoryData();
            string key = ProjectKey();
            var mapping = GetOrCreateObject(data, key);
            var symbolMapping = GetOrCreateObject(data, key + SymbolSuffix);
            var records = GetOrCreateObject(data, key + InstanceSuffix);

            foreach (var (blockName, symbol) in entries)
            {
                mapping[blockName] = symbol.Family.UniqueId;
                symbolMapping[blockName] = symbol.UniqueId;
            }

            foreach (var (blockName, instance) in placed)
            {
                if (!(records[blockName] is JsonArray arr))
                {
                    arr = new JsonArray();
                    records[blockName] = arr;
                }
                arr.Add(instance.UniqueId);
            }

            WriteHistoryData(data);
        }

        private void ForgetBlock(string blockName)
        {
            var data = LoadHistoryData();
            string key = ProjectKey();
            foreach (string suffix in new[] { "", SymbolSuffix, InstanceSuffix, RotationSuffix })
            {
                if (data[key + suffix] is JsonObject obj)
                    obj.Remove(blockName);
            }
            WriteHistoryData(data);
        }

        private static int CellCoord(double value) => (int)Math.Floor(value / GridCell);

        private (List<FamilyInstance> Targets, Element Family, bool Exact) FindRevertTargets(string blockName, Level level)
        {
            var data = LoadHistoryData();
            var mapping = GetStringMap(data, ProjectKey());
            mapping.TryGetValue(blockName, out string familyUid);
            Element family = !string.IsNullOrEmpty(familyUid) ? _doc.GetElement(familyUid) : null;
            if (family == null)
                return (new List<FamilyInstance>(), null, false);

            var records = GetStringListMap(data, ProjectKey() + InstanceSuffix);
            var targets = new Dictionary<long, FamilyInstance>();

            if (records.TryGetValue(blockName, out var recorded) && recorded.Count > 0)
            {
                foreach (string uid in recorded)
                {
                    Element element = _doc.GetElement(uid);
                    if (element is FamilyInstance fi)
                    {
                        var typeElem = _doc.GetElement(fi.GetTypeId()) as FamilySymbol;
                        if (typeElem != null && typeElem.Family.Name == family.Name)
                            targets[fi.Id.Value] = fi;
                    }
                }
                return (targets.Values.ToList(), family, true);
            }

            var cells = new Dictionary<(int, int), List<XYZ>>();
            foreach (XYZ pt in PointsOf(blockName))
            {
                var cellKey = (CellCoord(pt.X), CellCoord(pt.Y));
                if (!cells.TryGetValue(cellKey, out var list))
                {
                    list = new List<XYZ>();
                    cells[cellKey] = list;
                }
                list.Add(pt);
            }

            var collector = new FilteredElementCollector(_doc)
                .OfClass(typeof(FamilyInstance))
                .WherePasses(new ElementLevelFilter(level.Id));

            foreach (FamilyInstance element in collector)
            {
                if (!(element.Location is LocationPoint location)) continue;
                var typeElem = _doc.GetElement(element.GetTypeId()) as FamilySymbol;
                if (typeElem == null || typeElem.Family.Name != family.Name) continue;

                XYZ p = location.Point;
                int cx = CellCoord(p.X);
                int cy = CellCoord(p.Y);
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        if (cells.TryGetValue((cx + dx, cy + dy), out var pts))
                        {
                            foreach (XYZ q in pts)
                            {
                                if (Math.Abs(q.X - p.X) <= GridCell && Math.Abs(q.Y - p.Y) <= GridCell)
                                    targets[element.Id.Value] = element;
                            }
                        }
                    }
                }
            }

            return (targets.Values.ToList(), family, false);
        }

        private int? RevertBlock(string blockName, Level level)
        {
            var (targets, family, exact) = FindRevertTargets(blockName, level);
            if (family == null)
            {
                Warn($"Block '{blockName}' has no family assigned in the history.", "Nothing to revert");
                return null;
            }

            string msg = exact
                ? $"{targets.Count} instance(s) of family '{family.Name}' placed by this tool for block '{blockName}' will be deleted.\n\nThe block will return to Pending. Continue?"
                : $"There is no exact record for this block (it was placed with an earlier version).\nInstances of family '{family.Name}' were searched at the points of block '{blockName}' on level '{level.Name}': {targets.Count} will be deleted.\n\nThe block will return to Pending. Continue?";

            if (Msg.Show(msg, "Revert block", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return null;

            var ids = targets.Select(e => e.Id).ToList();
            int removed = 0;
            if (ids.Count > 0)
            {
                using (var t = new Transaction(_doc, "CAD to RVT - Revert block"))
                {
                    t.Start();
                    try
                    {
                        foreach (ElementId elementId in ids)
                        {
                            if (_doc.GetElement(elementId) != null)
                            {
                                _doc.Delete(elementId);
                                removed++;
                            }
                        }
                        t.Commit();
                    }
                    catch
                    {
                        if (t.HasStarted()) t.RollBack();
                        throw;
                    }
                }
            }

            ForgetBlock(blockName);
            _valueCache.Clear();
            return removed;
        }

        private Dictionary<(long, int, int), List<(double X, double Y, ElementId TypeId)>> BuildInstanceGrid(Level level, HashSet<long> familyIdValues)
        {
            var grid = new Dictionary<(long, int, int), List<(double, double, ElementId)>>();
            if (familyIdValues == null || familyIdValues.Count == 0)
                return grid;

            var familyOfType = new Dictionary<long, long>();
            var collector = new FilteredElementCollector(_doc)
                .OfClass(typeof(FamilyInstance))
                .WherePasses(new ElementLevelFilter(level.Id));

            foreach (FamilyInstance fi in collector)
            {
                if (!(fi.Location is LocationPoint loc)) continue;
                ElementId typeId = fi.GetTypeId();
                if (!familyOfType.TryGetValue(typeId.Value, out long familyValue))
                {
                    var sym = _doc.GetElement(typeId) as FamilySymbol;
                    if (sym == null) continue;
                    familyValue = sym.Family.Id.Value;
                    familyOfType[typeId.Value] = familyValue;
                }

                if (familyIdValues.Contains(familyValue))
                {
                    XYZ p = loc.Point;
                    var key = (familyValue, CellCoord(p.X), CellCoord(p.Y));
                    if (!grid.TryGetValue(key, out var list))
                    {
                        list = new List<(double, double, ElementId)>();
                        grid[key] = list;
                    }
                    list.Add((p.X, p.Y, typeId));
                }
            }

            return grid;
        }

        private static bool HasInstanceNear(Dictionary<(long, int, int), List<(double X, double Y, ElementId TypeId)>> grid, long familyValue, XYZ point)
        {
            int cx = CellCoord(point.X);
            int cy = CellCoord(point.Y);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (grid.TryGetValue((familyValue, cx + dx, cy + dy), out var list))
                    {
                        foreach (var (x, y, _) in list)
                        {
                            if (Math.Abs(x - point.X) <= GridCell && Math.Abs(y - point.Y) <= GridCell)
                                return true;
                        }
                    }
                }
            }
            return false;
        }

        private static Dictionary<long, ElementId> TypesNear(Dictionary<(long, int, int), List<(double X, double Y, ElementId TypeId)>> grid, long familyValue, XYZ point)
        {
            var found = new Dictionary<long, ElementId>();
            int cx = CellCoord(point.X);
            int cy = CellCoord(point.Y);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (grid.TryGetValue((familyValue, cx + dx, cy + dy), out var list))
                    {
                        foreach (var (x, y, typeId) in list)
                        {
                            if (Math.Abs(x - point.X) <= GridCell && Math.Abs(y - point.Y) <= GridCell)
                                found[typeId.Value] = typeId;
                        }
                    }
                }
            }
            return found;
        }

        private List<Element> RecordedAlive(Dictionary<string, List<string>> records, string blockName, Level level)
        {
            var alive = new List<Element>();
            if (!records.TryGetValue(blockName, out var uids)) return alive;
            foreach (string uid in uids)
            {
                try
                {
                    Element el = _doc.GetElement(uid);
                    if (el != null && el.LevelId.Value == level.Id.Value)
                        alive.Add(el);
                }
                catch { }
            }
            return alive;
        }

        private HashSet<long> FamilyTypeIds(long familyValue)
        {
            if (!_familyTypes.TryGetValue(familyValue, out var set))
            {
                set = new HashSet<long>();
                if (_doc.GetElement(new ElementId(familyValue)) is Family family)
                {
                    foreach (ElementId id in family.GetFamilySymbolIds())
                        set.Add(id.Value);
                }
                _familyTypes[familyValue] = set;
            }
            return set;
        }

        private void ComputeHistory(Level level)
        {
            var data = LoadHistoryData();
            var mapping = GetStringMap(data, ProjectKey());
            var pointsByName = new Dictionary<string, List<XYZ>>();
            foreach (var (name, point) in _blocks)
            {
                if (!pointsByName.TryGetValue(name, out var pts))
                {
                    pts = new List<XYZ>();
                    pointsByName[name] = pts;
                }
                pts.Add(point);
            }

            var familyValues = new Dictionary<string, long>();
            foreach (string name in pointsByName.Keys)
            {
                if (mapping.TryGetValue(name, out string uid) && !string.IsNullOrEmpty(uid))
                {
                    Element element = _doc.GetElement(uid);
                    if (element != null)
                        familyValues[name] = element.Id.Value;
                }
            }

            var grid = BuildInstanceGrid(level, new HashSet<long>(familyValues.Values));
            var records = GetStringListMap(data, ProjectKey() + InstanceSuffix);

            var placedAll = new List<HistoryEntry>();
            var pendingAll = new List<HistoryEntry>();
            int matchedTotal = 0;

            foreach (string name in pointsByName.Keys.OrderBy(n => n, StringComparer.Ordinal))
            {
                int total = pointsByName[name].Count;
                if (!familyValues.TryGetValue(name, out long famVal))
                {
                    pendingAll.Add(new HistoryEntry
                    {
                        DisplayText = $"{name}  —  0/{total}  ·  no family",
                        BlockName = name,
                        InfoText = $"Block: {name}\nPoints in the CAD: {total}\nFamily: (unassigned)\nPlaced: 0/{total}\nClick to add it to the next block box",
                        SearchText = name
                    });
                    continue;
                }

                string familyName = _doc.GetElement(mapping[name]).Name;
                int done = pointsByName[name].Count(p => HasInstanceNear(grid, famVal, p));
                var typeIdSet = FamilyTypeIds(famVal);
                var alive = RecordedAlive(records, name, level).Where(el => typeIdSet.Contains(el.GetTypeId().Value)).ToList();
                done = Math.Max(done, Math.Min(alive.Count, total));
                matchedTotal += done;

                if (done > 0)
                {
                    var foundTypes = new Dictionary<long, ElementId>();
                    foreach (XYZ p in pointsByName[name])
                    {
                        foreach (var kv in TypesNear(grid, famVal, p))
                            foundTypes[kv.Key] = kv.Value;
                    }
                    foreach (Element el in alive)
                        foundTypes[el.GetTypeId().Value] = el.GetTypeId();

                    var typeNames = foundTypes.Values
                        .Select(t => _doc.GetElement(t)?.Name ?? "")
                        .Distinct()
                        .OrderBy(n => n, StringComparer.Ordinal)
                        .ToList();
                    string joinedSlash = string.Join(" / ", typeNames);
                    string joinedComma = string.Join(", ", typeNames);

                    placedAll.Add(new HistoryEntry
                    {
                        DisplayText = $"{name}  —  {done}/{total}  ·  placed  —  {familyName}: {joinedSlash}",
                        BlockName = name,
                        InfoText = $"Block: {name}\nPoints in the CAD: {total}\nPlaced family: {familyName}\nType(s): {joinedComma}\nPlaced: {done}/{total}\nStatus: {(done == total ? "complete" : "partial")}",
                        SearchText = $"{name} {familyName}: {joinedSlash}"
                    });
                }

                if (done < total)
                {
                    pendingAll.Add(new HistoryEntry
                    {
                        DisplayText = $"{name}  —  {done}/{total}  ·  {total - done} missing  ·  family: {familyName}",
                        BlockName = name,
                        InfoText = $"Block: {name}\nPoints in the CAD: {total}\nFamily: {familyName}\nPlaced: {done}/{total}\nMissing: {total - done}\nClick to add it to the next block box",
                        SearchText = $"{name} {familyName}"
                    });
                }
            }

            _full["lstPlaced"] = placedAll;
            _full["lstPending"] = pendingAll;
            _diag = $"CAD blocks: {pointsByName.Count} ({_blocks.Count} pts)  ·  with family: {familyValues.Count}  ·  matched: {matchedTotal}"
                + (LastHistoryError != null ? "  ·  HISTORY FILE ERROR: " + LastHistoryError : "");
        }

        private void RenderList(Form window, string listName)
        {
            var titles = new Dictionary<string, (string LabelName, string Title)>
            {
                { "lstPlaced", ("lblPlaced", "Placed (Current)") },
                { "lstFamilies", ("lblFamilies", "Families (RVT)") },
                { "lstPending", ("lblPending", "CAD (Block)") }
            };
            var (labelName, title) = titles[listName];
            var entries = _full.TryGetValue(listName, out var raw) ? raw : new List<HistoryEntry>();
            if (listName == "lstPending")
                entries = entries.Where(e => !_usedBlocks.Contains(e.BlockName)).ToList();

            string filter = _filters.TryGetValue(listName, out string f) ? f : string.Empty;
            var terms = TextTools.Normalize(filter).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var shown = entries.Where(e => terms.All(t => TextTools.Normalize(e.SearchText).Contains(t))).ToList();

            _listNames[listName] = shown.Select(e => e.FamilyIndex.HasValue ? (object)e.FamilyIndex.Value : e.BlockName).ToList();
            _listInfo[listName] = shown.Select(e => e.InfoText).ToList();
            FillHistoryList(window, listName, labelName, title, shown.Select(e => e.DisplayText).ToList(), entries.Count);
        }

        private void ApplyPendingFilter()
        {
            Form window = FindHistoryWindow();
            if (window == null || !_historyReady) return;
            RenderList(window, "lstPending");
        }

        private void ComputeFamilies()
        {
            var symbolMapping = GetStringMap(LoadHistoryData(), ProjectKey() + SymbolSuffix);
            var blocksBySymbol = new Dictionary<string, List<string>>();
            foreach (string name in _names)
            {
                if (symbolMapping.TryGetValue(name, out string uid) && !string.IsNullOrEmpty(uid))
                {
                    if (!blocksBySymbol.TryGetValue(uid, out var list))
                    {
                        list = new List<string>();
                        blocksBySymbol[uid] = list;
                    }
                    list.Add(name);
                }
            }

            var full = new List<HistoryEntry>();
            for (int index = 0; index < _symbols.Count; index++)
            {
                var symbol = _symbols[index];
                string familyName = symbol.Family.Name;
                string typeName = symbol.Name;
                var used = blocksBySymbol.TryGetValue(symbol.UniqueId, out var u)
                    ? u.OrderBy(x => x, StringComparer.Ordinal).ToList()
                    : new List<string>();

                string count = used.Count > 0
                    ? $"assigned to {used.Count} block{(used.Count == 1 ? "" : "s")}"
                    : "no blocks assigned";
                string blocks = used.Count > 0 ? "\nBlocks: " + string.Join(", ", used) : "";

                full.Add(new HistoryEntry
                {
                    DisplayText = $"{familyName}: {typeName}  —  {count}",
                    FamilyIndex = index,
                    InfoText = $"Family: {familyName}\nType: {typeName}\n{char.ToUpper(count[0])}{count.Substring(1)}{blocks}\nClick to add it to the next family box",
                    SearchText = $"{familyName}: {typeName}"
                });
            }

            _full["lstFamilies"] = full;
        }

        private static Form FindHistoryWindow()
        {
            foreach (Form f in Application.OpenForms)
            {
                if (f.Name == HistoryFormName)
                    return f;
            }
            return null;
        }

        private static void LayoutHistory(Form form)
        {
            int width = form.ClientSize.Width;
            int avail = form.ClientSize.Height - 60 - 34;
            int[] weights = { 2, 3, 2 };
            int weightSum = weights.Sum();
            int top = 60;
            var sections = new[]
            {
                ("lblPlaced", "lstPlaced", "txtPlaced"),
                ("lblFamilies", "lstFamilies", "txtFamilies"),
                ("lblPending", "lstPending", "txtPending")
            };

            for (int i = 0; i < sections.Length; i++)
            {
                var (labelName, listName, searchName) = sections[i];
                int block = Math.Max(avail * weights[i] / weightSum, 70);
                var lbl = FindControl(form, labelName);
                lbl.Location = new DrawingPoint(10, top - 5);
                lbl.Size = new Size(225, 28);
                ((Label)lbl).TextAlign = ContentAlignment.MiddleLeft;

                int searchX = 245;
                if (labelName == "lblPlaced")
                {
                    FindControl(form, "btnRevert").Location = new DrawingPoint(245, top - 1);
                    searchX = 338;
                }

                var search = FindControl(form, searchName);
                search.Location = new DrawingPoint(searchX, top - 1);
                search.Width = Math.Max(width - 10 - searchX, 60);

                var lst = FindControl(form, listName);
                lst.Location = new DrawingPoint(10, top + 26);
                lst.Size = new Size(width - 20, block - 34);
                top += block;
            }

            FindControl(form, "lblHeader").Width = width - 20;
            var updated = FindControl(form, "lblUpdated");
            updated.Location = new DrawingPoint(10, form.ClientSize.Height - 28);
            updated.Width = width - 20;
        }

        private string HistoryInfoAt(string listName, int index)
        {
            if (_listInfo.TryGetValue(listName, out var details) && index >= 0 && index < details.Count)
                return details[index];
            return string.Empty;
        }

        private Form BuildHistoryForm()
        {
            int width = 560;
            var area = Screen.PrimaryScreen.WorkingArea;
            var form = new Form
            {
                Name = HistoryFormName,
                Text = "CAD to RVT - History",
                FormBorderStyle = FormBorderStyle.SizableToolWindow,
                ClientSize = new Size(width, Math.Min(area.Height - 80, 960)),
                MinimumSize = new Size(480, 420),
                ShowInTaskbar = false,
                AutoScaleMode = AutoScaleMode.None,
                BackColor = Theme.Bg,
                ForeColor = Theme.Text,
                Font = new Font("Segoe UI", 9f),
                StartPosition = FormStartPosition.Manual
            };
            form.Location = new DrawingPoint(area.Left + area.Width - form.Width - 10, area.Top + 20);
            Theme.DarkTitleBar(form);

            MakeLabel(form, "", 10, 8, 450, 44, true).Name = "lblHeader";

            var sections = new[]
            {
                ("lblPlaced", "lstPlaced", "Placed (Current)", Theme.ListPlaced),
                ("lblFamilies", "lstFamilies", "Families (RVT)", Theme.ListFamilies),
                ("lblPending", "lstPending", "CAD (Block)", Theme.ListPending)
            };
            foreach (var (labelName, listName, title, color) in sections)
            {
                var lbl = MakeLabel(form, title, 10, 0, 450, 22);
                lbl.Name = labelName;
                lbl.ForeColor = color;
                lbl.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
                MakeList(form, 10, 0, 450, 100, listName);
            }

            MakeLabel(form, "", 10, 0, 450, 22, true).Name = "lblUpdated";

            foreach (var (searchName, listName) in new[] { ("txtPlaced", "lstPlaced"), ("txtFamilies", "lstFamilies"), ("txtPending", "lstPending") })
            {
                var txt = MakeTextBox(form, "", 190, 0, 200);
                txt.Name = searchName;
                txt.PlaceholderText = "Search...";
                string ln = listName;
                txt.TextChanged += (s, e) =>
                {
                    _filters[ln] = txt.Text;
                    if (_historyReady)
                    {
                        ((ListBox)FindControl(form, ln)).TopIndex = 0;
                        RenderList(form, ln);
                    }
                };
            }

            var btnRevert = MakeButton(form, "Revert", 190, 56, 85, 24);
            btnRevert.Name = "btnRevert";
            btnRevert.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            btnRevert.BackColor = Theme.DangerBg;
            btnRevert.ForeColor = Theme.DangerFg;
            btnRevert.FlatAppearance.BorderColor = Theme.DangerBorder;

            LayoutHistory(form);
            form.Resize += (s, e) => LayoutHistory(form);

            var tip = NewTip();
            tip.SetToolTip(btnRevert, "Deletes from Revit the instances of the block selected in Placed and returns it to Pending");
            foreach (string listName in new[] { "lstPlaced", "lstFamilies", "lstPending" })
            {
                var lst = (ListBox)FindControl(form, listName);
                string ln = listName;
                AttachListTip(lst, tip, i => HistoryInfoAt(ln, i));
            }

            HookBringToFront(form);
            return form;
        }

        private void CloseHistory()
        {
            var toClose = Application.OpenForms.Cast<Form>().Where(f => f.Name.StartsWith(HistoryFormPrefix, StringComparison.Ordinal)).ToList();
            foreach (var f in toClose)
                f.Close();
            _historyReady = false;
        }

        private void OpenHistory()
        {
            CloseHistory();
            _filters = new Dictionary<string, string>();
            var window = BuildHistoryForm();
            // Owned by the Revit window (same owner as the main dialog): both stay above Revit,
            // and whichever one is clicked comes to the front over the other.
            if (_owner != null) window.Show(_owner);
            else window.Show();
            window.Enabled = true;
            window.BringToFront();
            _historyReady = true;
        }

        private static bool SyncItems(ListBox lst, List<string> oldItems, List<string> newItems)
        {
            int keep = 0;
            var removed = new List<int>();
            for (int j = 0; j < oldItems.Count; j++)
            {
                if (keep < newItems.Count && oldItems[j] == newItems[keep])
                    keep++;
                else
                    removed.Add(j);
            }
            if (keep == newItems.Count)
            {
                for (int k = removed.Count - 1; k >= 0; k--)
                    lst.Items.RemoveAt(removed[k]);
                return true;
            }

            int matched = 0;
            var added = new List<int>();
            for (int j = 0; j < newItems.Count; j++)
            {
                if (matched < oldItems.Count && newItems[j] == oldItems[matched])
                    matched++;
                else
                    added.Add(j);
            }
            if (matched == oldItems.Count)
            {
                foreach (int j in added)
                    lst.Items.Insert(j, newItems[j]);
                return true;
            }

            return false;
        }

        private static void FillHistoryList(Form window, string listName, string labelName, string title, List<string> items, int? total = null)
        {
            var lst = (ListBox)FindControl(window, listName);
            var old = lst.Items.Cast<object>().Select(x => x.ToString()).ToList();
            int previousTop = lst.TopIndex;

            lst.BeginUpdate();
            if (!old.SequenceEqual(items) && !SyncItems(lst, old, items))
            {
                lst.Items.Clear();
                foreach (string item in items)
                    lst.Items.Add(item);
                int visible = Math.Max(lst.ClientSize.Height / Math.Max(lst.ItemHeight, 1), 1);
                lst.TopIndex = Math.Max(0, Math.Min(previousTop, items.Count - visible));
            }

            // Owner-drawn lists do not size their horizontal scroll range automatically.
            int maxWidth = 0;
            foreach (string item in items)
                maxWidth = Math.Max(maxWidth, TextRenderer.MeasureText(item, lst.Font).Width);
            lst.HorizontalExtent = maxWidth + 16;
            lst.EndUpdate();

            var lbl = FindControl(window, labelName);
            lbl.Text = (!total.HasValue || total.Value == items.Count)
                ? $"{title}  ·  {items.Count}"
                : $"{title}  ·  {items.Count} of {total.Value}";
        }

        private void RefreshHistory(ImportInstance cad, Level level)
        {
            if (!_historyReady) return;
            var window = FindHistoryWindow();
            if (window == null) return;

            ComputeHistory(level);
            ComputeFamilies();
            _listNames = new Dictionary<string, List<object>>();

            FindControl(window, "lblHeader").Text = $"CAD: {cad.Category.Name}   |   Level: {level.Name}";
            foreach (string listName in new[] { "lstPlaced", "lstFamilies", "lstPending" })
                RenderList(window, listName);
            FindControl(window, "lblUpdated").Text = "Updated " + DateTime.Now.ToString("HH:mm:ss") + "  ·  " + _diag;
        }

        private void UpdateHistory(ComboBox cboCad, ComboBox cboLevel)
        {
            Revit(() =>
            {
                if (cboCad.SelectedIndex >= 0 && cboLevel.SelectedIndex >= 0)
                    RefreshHistory(_cads[cboCad.SelectedIndex], _levels[cboLevel.SelectedIndex]);
            });
        }

        private EventHandler MakeRevertHandler(ComboBox cboCad, ComboBox cboLevel, Label statusLabel)
        {
            return (sender, args) => Revit(() =>
            {
                var window = FindHistoryWindow();
                if (window == null) return;
                int index = ((ListBox)FindControl(window, "lstPlaced")).SelectedIndex;
                var names = _listNames.TryGetValue("lstPlaced", out var list) ? list.Cast<string>().ToList() : new List<string>();
                if (index < 0 || index >= names.Count)
                {
                    Warn("First select a block in the Placed list.", "Revert");
                    return;
                }
                if (cboLevel.SelectedIndex < 0)
                {
                    Warn("Select a target level.");
                    return;
                }
                int? removed;
                try
                {
                    removed = RevertBlock(names[index], _levels[cboLevel.SelectedIndex]);
                }
                catch (Exception ex)
                {
                    Msg.Show(ex.Message, "Error reverting", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                if (!removed.HasValue) return;
                statusLabel.Text = $"Block '{names[index]}' reverted: {removed.Value} instance(s) deleted; it returns to Pending.";
                UpdateHistory(cboCad, cboLevel);
            });
        }

        private static void AttachHistoryClicks(MouseEventHandler onBlock, MouseEventHandler onFamily, EventHandler onRevert)
        {
            var window = FindHistoryWindow();
            if (window != null)
            {
                FindControl(window, "btnRevert").Click += onRevert;
                ((ListBox)FindControl(window, "lstPending")).MouseClick += onBlock;
                ((ListBox)FindControl(window, "lstFamilies")).MouseClick += onFamily;
            }
        }

        private static void DetachHistoryClicks(MouseEventHandler onBlock, MouseEventHandler onFamily, EventHandler onRevert)
        {
            var window = FindHistoryWindow();
            if (window != null)
            {
                FindControl(window, "btnRevert").Click -= onRevert;
                ((ListBox)FindControl(window, "lstPending")).MouseClick -= onBlock;
                ((ListBox)FindControl(window, "lstFamilies")).MouseClick -= onFamily;
            }
        }

        private int? FamilyIndexAt(ListBox listBox, MouseEventArgs args)
        {
            if (!_listNames.TryGetValue("lstFamilies", out var keys)) keys = new List<object>();
            int index = listBox.IndexFromPoint(args.Location);
            listBox.ClearSelected();
            if (index >= 0 && index < keys.Count && keys[index] is int famIdx)
                return famIdx;
            return null;
        }

        private string PendingNameAt(ListBox listBox, MouseEventArgs args)
        {
            if (!_listNames.TryGetValue(listBox.Name, out var names)) names = new List<object>();
            int index = listBox.IndexFromPoint(args.Location);
            listBox.ClearSelected();
            if (index >= 0 && index < names.Count && names[index] is string name && _names.Contains(name))
                return name;
            return null;
        }

        // --------------------------------------------------------------------
        // Main window (side navigation + options area)
        // --------------------------------------------------------------------

        private void RunMain()
        {
            var views = GetPlanViews();
            var area = Screen.PrimaryScreen.WorkingArea;

            {
                var form = new Form();
                _mainForm = form;
                int startWidth = Math.Min(1240, area.Width - 20);
                int startHeight = Math.Min(680, area.Height - 40);
                SetupForm(form, "CAD to RVT", startWidth, startHeight);
                form.FormBorderStyle = FormBorderStyle.Sizable;
                form.MinimumSize = new Size(Math.Min(1020, startWidth), 580);
                form.MaximizeBox = true;

                // Left navigation tree
                var tvNav = new TreeView
                {
                    Location = new DrawingPoint(12, 12),
                    Size = new Size(215, form.ClientSize.Height - 58),
                    BackColor = Theme.Input,
                    ForeColor = Theme.Text,
                    LineColor = Theme.Border,
                    BorderStyle = BorderStyle.FixedSingle,
                    ShowLines = true,
                    ShowPlusMinus = true,
                    ShowRootLines = true,
                    HideSelection = false,
                    Font = new Font("Segoe UI", 9f),
                    DrawMode = TreeViewDrawMode.OwnerDrawText
                };
                tvNav.DrawNode += (s, e) =>
                {
                    bool selected = (e.State & TreeNodeStates.Selected) != 0;
                    using (var br = new SolidBrush(selected ? Theme.Selection : Theme.Input))
                        e.Graphics.FillRectangle(br, e.Bounds);
                    TextRenderer.DrawText(e.Graphics, e.Node.Text, tvNav.Font, e.Bounds,
                        selected ? Theme.Accent : Theme.Text,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
                };
                Theme.DarkNative(tvNav);
                var nodePlace = new TreeNode("Place blocks") { Name = "place" };
                var nodeRotate = new TreeNode("Adjust rotation") { Name = "rotate" };
                tvNav.Nodes.Add(nodePlace);
                tvNav.Nodes.Add(nodeRotate);
                form.Controls.Add(tvNav);

                // Right content container
                var pnlContent = new Panel
                {
                    Location = new DrawingPoint(239, 12),
                    Size = new Size(form.ClientSize.Width - 251, form.ClientSize.Height - 58),
                    BackColor = Theme.Bg
                };
                form.Controls.Add(pnlContent);

                // Bottom bar (status + Close button)
                var lblStatus = MakeLabel(form, "Ready. Select a CAD to begin.", 12, form.ClientSize.Height - 36, form.ClientSize.Width - 130, 26);
                lblStatus.ForeColor = Theme.Muted;
                _statusLabel = lblStatus;

                var btnClose = MakeButton(form, "Close", form.ClientSize.Width - 108, form.ClientSize.Height - 38, 96, 26);
                btnClose.Click += (s, e) => form.Close();
                form.CancelButton = btnClose;

                // ------------------------------------------------------------
                // Panel 1: Place blocks (1 to 5)
                // ------------------------------------------------------------
                var pnlPlace = new Panel
                {
                    Dock = DockStyle.Fill,
                    BackColor = Theme.Bg
                };
                pnlContent.Controls.Add(pnlPlace);

                var grpCommon = MakeGroup(pnlPlace, " 1. Source CAD and level (shared by all blocks) ", 0, 0, 1100, 88);
                var lblCadTitle = MakeLabel(grpCommon, "CAD file loaded in the project:", 14, 24, 520);
                var cboCad = MakeCombo(grpCommon, 14, 48, 520, 700);
                FillCadCombo(cboCad);
                var lblLevelTitle = MakeLabel(grpCommon, "Target level:", 554, 24, 520);
                var cboLevel = MakeCombo(grpCommon, 554, 48, 520, 500);
                FillLevelCombo(cboLevel);

                var grpRows = MakeGroup(pnlPlace, $" 2. Blocks to place (leave \"{UnusedText}\" on the ones you don't need) ", 0, 98, 1100, 270);
                var headers = new[]
                {
                    MakeLabel(grpRows, "Block", 36, 28, 180, 20),
                    MakeLabel(grpRows, "Family to place", 222, 28, 240, 20),
                    MakeLabel(grpRows, "Instance 1", 468, 28, 140, 20),
                    MakeLabel(grpRows, "Value 1", 614, 28, 100, 20),
                    MakeLabel(grpRows, "Instance 2", 720, 28, 140, 20),
                    MakeLabel(grpRows, "Value 2", 866, 28, 100, 20)
                };
                foreach (var header in headers)
                    header.Font = new Font("Segoe UI", 9f, FontStyle.Bold);

                var rowBlock = new List<ComboBox>();
                var rowFamily = new List<ComboBox>();
                var rowParam1 = new List<SuggestBox>();
                var rowValue1 = new List<SuggestBox>();
                var rowParam2 = new List<SuggestBox>();
                var rowValue2 = new List<SuggestBox>();
                var rowDelete = new List<Button>();

                for (int i = 0; i < MaxBlocks; i++)
                {
                    int y = 56 + i * 40;
                    MakeLabel(grpRows, (i + 1).ToString(), 12, y + 4, 22);
                    rowBlock.Add(MakeCombo(grpRows, 36, y, 180, 500));
                    var cboFam = MakeCombo(grpRows, 222, y, 240, 800);
                    FillFamilyCombo(cboFam);
                    rowFamily.Add(cboFam);
                    rowParam1.Add(MakeSuggest(grpRows, 468, y, 140));
                    rowValue1.Add(MakeSuggest(grpRows, 614, y, 100));
                    rowParam2.Add(MakeSuggest(grpRows, 720, y, 140));
                    rowValue2.Add(MakeSuggest(grpRows, 866, y, 100));
                    var btnDel = MakeButton(grpRows, "✕", 972, y, 33, 24);
                    btnDel.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
                    btnDel.ForeColor = Theme.DangerFg;
                    rowDelete.Add(btnDel);
                }

                var btnReplicate = MakeButton(pnlPlace, "Replicate families", 0, 378, 350, 32);
                btnReplicate.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);

                var btnShowHistory = MakeButton(pnlPlace, "Show history", 360, 378, 200, 32);
                btnShowHistory.Font = new Font("Segoe UI", 9.5f);

                var btnClear = MakeButton(pnlPlace, "Clear fields", 570, 378, 350, 32);
                btnClear.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
                btnClear.BackColor = Theme.DangerBg;
                btnClear.ForeColor = Theme.DangerFg;
                btnClear.FlatAppearance.BorderColor = Theme.DangerBorder;

                var btnExecute = MakeButton(pnlPlace, "Place blocks in Revit", 0, 418, 1100, 40, true);
                btnExecute.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);

                // Suggestion providers (parameters come from the row's family; values from the row's parameter)
                FamilySymbol FamilyAt(int row) =>
                    rowFamily[row].SelectedIndex >= 0 ? _symbols[rowFamily[row].SelectedIndex] : null;

                Level ActiveLevel() =>
                    cboLevel.SelectedIndex >= 0 ? _levels[cboLevel.SelectedIndex] : _levels.FirstOrDefault();

                // Suggestions are read through the ExternalEvent and cached; the box refreshes itself when they are ready.
                IReadOnlyList<SuggestItem> ParamItems(int row, SuggestBox box)
                {
                    var symbol = FamilyAt(row);
                    if (symbol == null)
                    {
                        lblStatus.Text = $"Select a family in box {row + 1} to list its parameters.";
                        return Array.Empty<SuggestItem>();
                    }
                    if (TryGetParamItems(symbol, out var cached)) return cached;
                    Revit(() =>
                    {
                        try { BuildParamItems(symbol, ActiveLevel()); }
                        catch (Exception ex)
                        {
                            lblStatus.Text = "Could not read the family parameters: " + ex.Message;
                            return;
                        }
                        box.RefreshSuggestions();
                    });
                    return TryGetParamItems(symbol, out cached) ? cached : null;
                }

                IReadOnlyList<SuggestItem> ValueItems(int row, SuggestBox paramBox, SuggestBox valueBox)
                {
                    var symbol = FamilyAt(row);
                    string name = (paramBox.Text ?? string.Empty).Trim();
                    if (symbol == null || name.Length == 0)
                        return Array.Empty<SuggestItem>();
                    if (TryGetValueItems(symbol, name, out var cached)) return cached;
                    Revit(() =>
                    {
                        try { BuildValueItems(symbol, ActiveLevel(), name); }
                        catch (Exception ex)
                        {
                            lblStatus.Text = "Could not read value suggestions: " + ex.Message;
                            return;
                        }
                        valueBox.RefreshSuggestions();
                    });
                    return TryGetValueItems(symbol, name, out cached) ? cached : null;
                }

                // ------------------------------------------------------------
                // Panel 2: Adjust rotation (grid layout that scales with the window)
                // ------------------------------------------------------------
                var pnlRotate = new Panel
                {
                    Dock = DockStyle.Fill,
                    BackColor = Theme.Bg,
                    Visible = false
                };
                pnlContent.Controls.Add(pnlRotate);

                var tlpRot = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    ColumnCount = 2,
                    RowCount = 5,
                    BackColor = Theme.Bg,
                    Margin = Padding.Empty,
                    Padding = Padding.Empty
                };
                tlpRot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
                tlpRot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
                tlpRot.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));
                tlpRot.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
                tlpRot.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));
                tlpRot.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
                tlpRot.RowStyles.Add(new RowStyle(SizeType.Absolute, 48f));
                pnlRotate.Controls.Add(tlpRot);

                var lblCadRot = NewLabel("CAD file loaded in the project:", 0, 0, 100);
                lblCadRot.Name = "lblCadRot";
                lblCadRot.Dock = DockStyle.Fill;
                lblCadRot.TextAlign = ContentAlignment.BottomLeft;
                lblCadRot.Margin = new Padding(0, 0, 6, 0);
                tlpRot.Controls.Add(lblCadRot, 0, 0);

                var cboCadRot = MakeCombo(null, 0, 0, 100, 700);
                cboCadRot.Name = "cboCadRot";
                cboCadRot.Dock = DockStyle.Top;
                cboCadRot.Margin = new Padding(0, 4, 6, 0);
                FillCadCombo(cboCadRot);
                tlpRot.Controls.Add(cboCadRot, 0, 1);

                var lblViewRot = NewLabel("Plan view:", 0, 0, 100);
                lblViewRot.Name = "lblViewRot";
                lblViewRot.Dock = DockStyle.Fill;
                lblViewRot.TextAlign = ContentAlignment.BottomLeft;
                lblViewRot.Margin = new Padding(6, 0, 0, 0);
                tlpRot.Controls.Add(lblViewRot, 1, 0);

                var cboViewRot = MakeCombo(null, 0, 0, 100, 700);
                cboViewRot.Name = "cboViewRot";
                cboViewRot.Dock = DockStyle.Top;
                cboViewRot.Margin = new Padding(6, 4, 0, 0);
                foreach (var v in views)
                    cboViewRot.Items.Add($"{v.Name}  ·  {v.GenLevel.Name}");
                tlpRot.Controls.Add(cboViewRot, 1, 1);

                int rotColumn = 0;
                foreach (var (labelName, title, color, searchName, listName) in new[]
                {
                    ("lblUncal", "Uncalibrated (0)", Theme.ListPending, "txtUncal", "lstUncal"),
                    ("lblCal", "Calibrated (0)", Theme.ListPlaced, "txtCal", "lstCal")
                })
                {
                    var margin = rotColumn == 0 ? new Padding(0, 0, 6, 0) : new Padding(6, 0, 0, 0);

                    // Header cell: title on the left, search box filling the rest of the cell.
                    var head = new Panel { Dock = DockStyle.Fill, Margin = margin, BackColor = Theme.Bg };
                    var txt = MakeTextBox(null, "", 0, 0, 100);
                    txt.Name = searchName;
                    txt.PlaceholderText = "Search...";
                    txt.Dock = DockStyle.Fill;
                    head.Controls.Add(txt); // Fill control first, then the edge-docked label.
                    var lbl = NewLabel(title, 0, 0, 160);
                    lbl.Name = labelName;
                    lbl.Dock = DockStyle.Left;
                    lbl.TextAlign = ContentAlignment.MiddleLeft;
                    lbl.ForeColor = color;
                    lbl.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
                    head.Controls.Add(lbl);
                    // Vertically center the search box in the header cell.
                    head.Padding = new Padding(0, 8, 0, 8);
                    tlpRot.Controls.Add(head, rotColumn, 2);

                    var lb = MakeList(null, 0, 0, 100, 100, listName);
                    lb.Dock = DockStyle.Fill;
                    lb.Margin = margin;
                    tlpRot.Controls.Add(lb, rotColumn, 3);
                    rotColumn++;
                }

                var lblRotStatus = NewLabel("Click a block under Uncalibrated to calibrate it. Click one that is already calibrated to reapply or recalibrate.", 0, 0, 100, 40, true);
                lblRotStatus.Name = "lblRotStatus";
                lblRotStatus.Dock = DockStyle.Fill;
                lblRotStatus.TextAlign = ContentAlignment.MiddleLeft;
                tlpRot.Controls.Add(lblRotStatus, 0, 4);
                tlpRot.SetColumnSpan(lblRotStatus, 2);

                // ------------------------------------------------------------
                // Layout of the "Place blocks" panel
                // ------------------------------------------------------------
                void LayoutAll()
                {
                    int cw = form.ClientSize.Width;
                    int ch = form.ClientSize.Height;

                    tvNav.Location = new DrawingPoint(12, 12);
                    tvNav.Size = new Size(215, Math.Max(ch - 58, 200));

                    pnlContent.Location = new DrawingPoint(239, 12);
                    pnlContent.Size = new Size(Math.Max(cw - 251, 500), Math.Max(ch - 58, 200));

                    lblStatus.Location = new DrawingPoint(12, ch - 34);
                    lblStatus.Width = Math.Max(cw - 130, 200);
                    btnClose.Location = new DrawingPoint(cw - 108, ch - 38);

                    int gw = pnlContent.ClientSize.Width;
                    grpCommon.Width = gw;
                    grpRows.Width = gw;
                    int half = (gw - 42) / 2;
                    cboCad.Width = half;
                    lblCadTitle.Width = half;
                    cboLevel.Left = 28 + half;
                    cboLevel.Width = half;
                    lblLevelTitle.Left = 28 + half;
                    lblLevelTitle.Width = half;

                    int gap = 6;
                    int delW = 34;
                    int[] weights = { 24, 28, 18, 12, 18, 12 };
                    int weightSum = weights.Sum();
                    int flex = gw - 36 - 12 - delW - gap * weights.Length;
                    var widths = weights.Select(w => Math.Max(flex * w / weightSum, 70)).ToArray();
                    var xs = new int[weights.Length];
                    int x = 36;
                    for (int k = 0; k < widths.Length; k++)
                    {
                        xs[k] = x;
                        x += widths[k] + gap;
                    }

                    for (int i = 0; i < MaxBlocks; i++)
                    {
                        Control[] controls = { rowBlock[i], rowFamily[i], rowParam1[i], rowValue1[i], rowParam2[i], rowValue2[i] };
                        for (int k = 0; k < controls.Length; k++)
                        {
                            controls[k].Left = xs[k];
                            controls[k].Width = widths[k];
                        }
                        rowDelete[i].Left = xs[5] + widths[5] + gap;
                        rowDelete[i].Width = delW;
                    }

                    for (int k = 0; k < headers.Length; k++)
                    {
                        headers[k].Left = xs[k];
                        headers[k].Width = widths[k];
                    }

                    int histBtnW = 165;
                    int sideBtnW = (gw - histBtnW - 24) / 2;
                    btnReplicate.Left = 0;
                    btnReplicate.Width = sideBtnW;
                    btnShowHistory.Left = sideBtnW + 12;
                    btnShowHistory.Width = histBtnW;
                    btnClear.Left = sideBtnW + 12 + histBtnW + 12;
                    btnClear.Width = Math.Max(gw - btnClear.Left, 100);
                    btnExecute.Width = gw;
                }

                LayoutAll();
                form.Resize += (s, e) => LayoutAll();

                // ------------------------------------------------------------
                // Place blocks and History events
                // ------------------------------------------------------------
                int nextClick = 0;
                int nextFamClick = 0;

                cboCad.SelectedIndexChanged += (s, e) => Revit(() =>
                {
                    if (cboCad.SelectedIndex < 0) return;
                    LoadCadBlocks(cboCad.SelectedIndex);
                    foreach (var cbo in rowBlock)
                    {
                        cbo.Items.Clear();
                        cbo.Items.Add(UnusedText);
                        foreach (string n in _names)
                            cbo.Items.Add(n);
                        cbo.SelectedIndex = 0;
                    }
                    nextClick = 0;
                    nextFamClick = 0;
                    lblStatus.Text = $"Distinct blocks: {_names.Count}  |  Total insertions: {_blocks.Count}";
                    UpdateHistory(cboCad, cboLevel);
                });

                cboLevel.SelectedIndexChanged += (s, e) => UpdateHistory(cboCad, cboLevel);

                MouseEventHandler onPendingClick = (s, e) =>
                {
                    string name = PendingNameAt((ListBox)s, e);
                    if (name == null) return;
                    int comboIndex = _names.IndexOf(name) + 1;
                    if (rowBlock.Any(cbo => cbo.SelectedIndex == comboIndex))
                    {
                        lblStatus.Text = $"'{name}' is already in one of the boxes.";
                        return;
                    }
                    int row = nextClick % MaxBlocks;
                    rowBlock[row].SelectedIndex = comboIndex;
                    nextClick = row + 1;
                    lblStatus.Text = $"'{name}' added to box {row + 1}.";
                };

                EventHandler onRevert = MakeRevertHandler(cboCad, cboLevel, lblStatus);

                MouseEventHandler onFamilyClick = (s, e) =>
                {
                    int? index = FamilyIndexAt((ListBox)s, e);
                    if (!index.HasValue) return;
                    int row = nextFamClick % MaxBlocks;
                    rowFamily[row].SelectedIndex = index.Value;
                    nextFamClick = row + 1;
                    lblStatus.Text = $"Family '{rowFamily[row].Text}' added to box {row + 1}.";
                };

                void EnsureHistoryOpen()
                {
                    if (FindHistoryWindow() == null)
                    {
                        OpenHistory();
                        AttachHistoryClicks(onPendingClick, onFamilyClick, onRevert);
                        form.Activate();
                    }
                    UpdateHistory(cboCad, cboLevel);
                }

                void EnsureHistoryClosed()
                {
                    DetachHistoryClicks(onPendingClick, onFamilyClick, onRevert);
                    CloseHistory();
                }

                btnShowHistory.Click += (s, e) => EnsureHistoryOpen();

                btnClear.Click += (s, e) =>
                {
                    for (int i = 0; i < MaxBlocks; i++)
                    {
                        if (rowBlock[i].Items.Count > 0) rowBlock[i].SelectedIndex = 0;
                        rowFamily[i].SelectedIndex = -1;
                        rowParam1[i].Text = "";
                        rowValue1[i].Text = "";
                        rowParam2[i].Text = "";
                        rowValue2[i].Text = "";
                    }
                    nextClick = 0;
                    nextFamClick = 0;
                    lblStatus.Text = "Fields cleared.";
                };

                btnReplicate.Click += (s, e) =>
                {
                    using (var dlg = new Form())
                    {
                        SetupForm(dlg, "Replicate families", 620, 480);
                        dlg.TopMost = true;
                        dlg.ShowInTaskbar = false;
                        MakeLabel(dlg, "Copy the family from box:", 20, 15, 560);
                        var cboSource = MakeCombo(dlg, 20, 40, 565, 700);
                        for (int i = 0; i < MaxBlocks; i++)
                        {
                            string famText = string.IsNullOrEmpty(rowFamily[i].Text) ? "(no family)" : rowFamily[i].Text;
                            cboSource.Items.Add($"Box {i + 1}  —  {famText}");
                        }
                        cboSource.SelectedIndex = 0;
                        MakeLabel(dlg, "And paste it into boxes:", 20, 85, 560);

                        var checks = new List<CheckBox>();
                        for (int i = 0; i < MaxBlocks; i++)
                        {
                            var chk = new CheckBox
                            {
                                Text = $"Box {i + 1}",
                                Location = new DrawingPoint(30, 112 + i * 30),
                                Size = new Size(540, 26),
                                ForeColor = Theme.Text,
                                BackColor = Theme.Bg
                            };
                            dlg.Controls.Add(chk);
                            checks.Add(chk);
                        }

                        var chkFamilies = new CheckBox
                        {
                            Text = "Copy families to place",
                            Location = new DrawingPoint(30, 270),
                            Size = new Size(540, 26),
                            Checked = true,
                            ForeColor = Theme.Text,
                            BackColor = Theme.Bg
                        };
                        dlg.Controls.Add(chkFamilies);

                        var chkParams = new CheckBox
                        {
                            Text = "Copy parameters and their values",
                            Location = new DrawingPoint(30, 298),
                            Size = new Size(540, 26),
                            Checked = true,
                            ForeColor = Theme.Text,
                            BackColor = Theme.Bg
                        };
                        dlg.Controls.Add(chkParams);

                        MakeLabel(dlg, "Choose to copy the families, the parameters, or both. CAD blocks are not touched. Whatever the target boxes already contain is replaced.", 20, 335, 565, 40, true);

                        void SyncTargets()
                        {
                            int srcIdx = cboSource.SelectedIndex;
                            for (int i = 0; i < checks.Count; i++)
                            {
                                checks[i].Enabled = i != srcIdx;
                                checks[i].Checked = i != srcIdx;
                            }
                        }

                        cboSource.SelectedIndexChanged += (s2, e2) => SyncTargets();
                        SyncTargets();

                        var btnOk = MakeButton(dlg, "Replicate", 20, 390, 280, 34, true);
                        btnOk.DialogResult = DialogResult.OK;

                        void SyncOk() => btnOk.Enabled = chkFamilies.Checked || chkParams.Checked;
                        chkFamilies.CheckedChanged += (s2, e2) => SyncOk();
                        chkParams.CheckedChanged += (s2, e2) => SyncOk();

                        var btnCancel = MakeButton(dlg, "Cancel", 310, 390, 275, 34);
                        btnCancel.DialogResult = DialogResult.Cancel;
                        dlg.AcceptButton = btnOk;
                        dlg.CancelButton = btnCancel;

                        if (dlg.ShowDialog() != DialogResult.OK) return;

                        int src = cboSource.SelectedIndex;
                        if (chkFamilies.Checked && rowFamily[src].SelectedIndex < 0)
                        {
                            Warn($"Box {src + 1} has no family selected.");
                            return;
                        }
                        var targets = Enumerable.Range(0, MaxBlocks).Where(i => checks[i].Checked && i != src).ToList();
                        if (targets.Count == 0)
                        {
                            Warn("Check at least one target box.");
                            return;
                        }

                        foreach (int t in targets)
                        {
                            if (chkFamilies.Checked)
                                rowFamily[t].SelectedIndex = rowFamily[src].SelectedIndex;
                            if (chkParams.Checked)
                            {
                                rowParam1[t].Text = rowParam1[src].Text;
                                rowValue1[t].Text = rowValue1[src].Text;
                                rowParam2[t].Text = rowParam2[src].Text;
                                rowValue2[t].Text = rowValue2[src].Text;
                            }
                        }

                        var parts = new List<string>();
                        if (chkFamilies.Checked) parts.Add("family");
                        if (chkParams.Checked) parts.Add("parameters");
                        lblStatus.Text = $"Replicated {string.Join(" and ", parts)} from box {src + 1} to: {string.Join(", ", targets.Select(t => t + 1))}.";
                    }
                };

                btnExecute.Click += (s, e) => Revit(() =>
                {
                    if (cboLevel.SelectedIndex < 0)
                    {
                        Warn("Select a target level.");
                        return;
                    }
                    var jobs = new List<PlacementJob>();
                    for (int i = 0; i < MaxBlocks; i++)
                    {
                        if (rowBlock[i].SelectedIndex <= 0) continue;
                        if (rowFamily[i].SelectedIndex < 0)
                        {
                            Warn($"Block {i + 1} is missing its family.");
                            return;
                        }
                        var (pairs, error) = ReadParamPairs(
                            new[] { (rowParam1[i].Text, rowValue1[i].Text), (rowParam2[i].Text, rowValue2[i].Text) },
                            $"Block {i + 1}: ");
                        if (error != null)
                        {
                            Warn(error, "Invalid data");
                            return;
                        }
                        string blockName = _names[rowBlock[i].SelectedIndex - 1];
                        jobs.Add(new PlacementJob
                        {
                            Points = PointsOf(blockName),
                            Symbol = _symbols[rowFamily[i].SelectedIndex],
                            ParamPairs = pairs,
                            BlockName = blockName
                        });
                    }
                    if (jobs.Count == 0)
                    {
                        Warn("Select at least one block.");
                        return;
                    }
                    RunJobs(jobs, _levels[cboLevel.SelectedIndex], lblStatus, () =>
                    {
                        foreach (var cbo in rowBlock) cbo.SelectedIndex = 0;
                        nextClick = 0;
                        nextFamClick = 0;
                        UpdateHistory(cboCad, cboLevel);
                    });
                });

                var tip = NewTip();
                foreach (var cbo in new[] { cboCad, cboLevel, cboCadRot, cboViewRot }.Concat(rowBlock).Concat(rowFamily))
                    AttachComboTip(cbo, tip);

                for (int i = 0; i < MaxBlocks; i++)
                {
                    int idx = i;

                    rowParam1[idx].ItemsProvider = () => ParamItems(idx, rowParam1[idx]);
                    rowParam2[idx].ItemsProvider = () => ParamItems(idx, rowParam2[idx]);
                    rowValue1[idx].ItemsProvider = () => ValueItems(idx, rowParam1[idx], rowValue1[idx]);
                    rowValue2[idx].ItemsProvider = () => ValueItems(idx, rowParam2[idx], rowValue2[idx]);

                    // Pre-load the parameter list as soon as a family is chosen
                    rowFamily[idx].SelectedIndexChanged += (s, e) =>
                    {
                        var chosen = FamilyAt(idx);
                        if (chosen == null) return;
                        Revit(() =>
                        {
                            try { BuildParamItems(chosen, ActiveLevel()); } catch { }
                        });
                    };

                    rowParam1[idx].SetToolTip(tip, "Parameter to set. Search or type a name: instance parameters first, then type parameters.");
                    rowParam2[idx].SetToolTip(tip, "Parameter to set. Search or type a name: instance parameters first, then type parameters.");
                    rowValue1[idx].SetToolTip(tip, "Value to assign. Pick a suggestion or type any value. Lengths in meters; Yes/No as Yes or No.");
                    rowValue2[idx].SetToolTip(tip, "Value to assign. Pick a suggestion or type any value. Lengths in meters; Yes/No as Yes or No.");

                    rowBlock[idx].SelectedIndexChanged += (s, e) =>
                    {
                        _usedBlocks = new HashSet<string>(rowBlock.Where(c => c.SelectedIndex > 0).Select(c => c.Text));
                        ApplyPendingFilter();
                    };
                    rowBlock[idx].SelectionChangeCommitted += (s, e) => nextClick = idx + 1;
                    rowFamily[idx].SelectionChangeCommitted += (s, e) => nextFamClick = idx + 1;
                    rowDelete[idx].Click += (s, e) =>
                    {
                        if (rowBlock[idx].Items.Count > 0) rowBlock[idx].SelectedIndex = 0;
                        rowFamily[idx].SelectedIndex = -1;
                        rowParam1[idx].Text = "";
                        rowValue1[idx].Text = "";
                        rowParam2[idx].Text = "";
                        rowValue2[idx].Text = "";
                        nextFamClick = idx;
                        lblStatus.Text = $"Box {idx + 1} cleared.";
                    };
                    tip.SetToolTip(rowDelete[idx], "Clear only this box");
                }

                // ------------------------------------------------------------
                // Adjust rotation events
                // ------------------------------------------------------------
                _rotFull = new Dictionary<string, List<HistoryEntry>>();
                _rotFilters = new Dictionary<string, string>();
                _rotNames = new Dictionary<string, List<string>>();
                _rotInfo = new Dictionary<string, List<string>>();

                void RefreshRotation(bool reloadBlocks = false)
                {
                    Revit(() => RefreshRotationCore(reloadBlocks));
                }

                void RefreshRotationCore(bool reloadBlocks)
                {
                    if (views.Count == 0)
                    {
                        lblRotStatus.Text = "The project has no plan views.";
                        return;
                    }
                    if (cboCadRot.SelectedIndex < 0 || cboViewRot.SelectedIndex < 0) return;
                    if (reloadBlocks) LoadCadBlocks(cboCadRot.SelectedIndex);

                    var (uncalibrated, calibrated) = RotationCandidates(views[cboViewRot.SelectedIndex].GenLevel);
                    _rotFull["lstUncal"] = uncalibrated;
                    _rotFull["lstCal"] = calibrated;
                    RenderRotList(form, "lstUncal");
                    RenderRotList(form, "lstCal");
                    lblRotStatus.Text = $"CAD blocks: {_names.Count}  |  With an assigned family in this view: {uncalibrated.Count + calibrated.Count}  |  {_diag}";
                }

                foreach (var (listName, searchName) in new[] { ("lstUncal", "txtUncal"), ("lstCal", "txtCal") })
                {
                    string ln = listName;
                    var box = (TextBox)FindControl(pnlRotate, searchName);
                    box.TextChanged += (s, e) =>
                    {
                        _rotFilters[ln] = box.Text;
                        ((ListBox)FindControl(pnlRotate, ln)).TopIndex = 0;
                        RenderRotList(form, ln);
                    };
                }

                string BlockAt(ListBox listBox, MouseEventArgs args)
                {
                    if (!_rotNames.TryGetValue(listBox.Name, out var names)) return null;
                    int index = listBox.IndexFromPoint(args.Location);
                    listBox.ClearSelected();
                    return (index >= 0 && index < names.Count) ? names[index] : null;
                }

                void Calibrate(string blockName)
                {
                    Revit(() => CalibrateCore(blockName));
                }

                void CalibrateCore(string blockName)
                {
                    if (views.Count == 0 || cboViewRot.SelectedIndex < 0) return;
                    var view = views[cboViewRot.SelectedIndex];
                    form.Opacity = 0.0;
                    try
                    {
                        RunCalibration(blockName, view, view.GenLevel);
                    }
                    finally
                    {
                        form.Opacity = 1.0;
                        form.Activate();
                    }
                    RefreshRotation();
                }

                ((ListBox)FindControl(pnlRotate, "lstUncal")).MouseClick += (s, e) =>
                {
                    string name = BlockAt((ListBox)s, e);
                    if (name != null) Calibrate(name);
                };

                ((ListBox)FindControl(pnlRotate, "lstCal")).MouseClick += (s, e) =>
                {
                    string name = BlockAt((ListBox)s, e);
                    if (name == null || views.Count == 0 || cboViewRot.SelectedIndex < 0) return;
                    double savedDelta = LoadRotations().TryGetValue(name, out double savedValue) ? savedValue : 0.0;
                    var answer = Msg.Choose(
                        $"This block already has a saved rotation ({DegreesText(savedDelta, true)}).\n\nReapply: apply that saved rotation to all its families in this view.\nCalibrate again: rotate it by hand and save a new rotation.\nCancel: close this message and change nothing.",
                        "Block already calibrated", MessageBoxIcon.Question,
                        ("Reapply", DialogResult.Yes, Theme.AccentDim, Theme.Accent),
                        ("Calibrate again", DialogResult.No, Theme.InfoDim, Theme.Info),
                        ("Cancel", DialogResult.Cancel, null, null));
                    if (answer == DialogResult.Yes)
                    {
                        try
                        {
                            Level reapplyLevel = views[cboViewRot.SelectedIndex].GenLevel;
                            Revit(() => ReapplyRotation(name, reapplyLevel));
                        }
                        catch (Exception ex)
                        {
                            Msg.Show(ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                    }
                    else if (answer == DialogResult.No)
                    {
                        Calibrate(name);
                    }
                };

                foreach (string listName in new[] { "lstUncal", "lstCal" })
                {
                    string ln = listName;
                    AttachListTip((ListBox)FindControl(pnlRotate, ln), tip, i =>
                        (_rotInfo.TryGetValue(ln, out var list) && i >= 0 && i < list.Count) ? list[i] : "");
                }

                cboCadRot.SelectedIndexChanged += (s, e) =>
                {
                    if (pnlRotate.Visible) RefreshRotation(true);
                };
                cboViewRot.SelectedIndexChanged += (s, e) =>
                {
                    if (pnlRotate.Visible) RefreshRotation();
                };

                // ------------------------------------------------------------
                // Section switching in the left navigation tree
                // ------------------------------------------------------------
                tvNav.AfterSelect += (s, e) =>
                {
                    if (e.Node == null) return;
                    if (e.Node.Name == "place")
                    {
                        pnlRotate.Visible = false;
                        pnlPlace.Visible = true;
                        EnsureHistoryOpen();
                    }
                    else if (e.Node.Name == "rotate")
                    {
                        EnsureHistoryClosed();
                        pnlPlace.Visible = false;
                        pnlRotate.Visible = true;
                        if (views.Count == 0)
                        {
                            Warn("The project has no plan views.", "Adjust rotation");
                            lblRotStatus.Text = "The project has no plan views.";
                        }
                        else
                        {
                            RefreshRotation(true);
                        }
                    }
                };

                form.Shown += (s, e) =>
                {
                    _usedBlocks = new HashSet<string>();
                    tvNav.SelectedNode = nodePlace;
                    EnsureHistoryOpen();
                };

                form.FormClosed += (s, e) =>
                {
                    _usedBlocks = new HashSet<string>();
                    EnsureHistoryClosed();
                    Shutdown();
                };

                var (cadIndex, levelIndex) = GetDefaultIndices();
                if (_levels.Count > 0) cboLevel.SelectedIndex = levelIndex;
                if (_cads.Count > 0) cboCad.SelectedIndex = cadIndex;
                if (views.Count > 0) cboViewRot.SelectedIndex = DefaultViewIndex(views);
                if (_cads.Count > 0) cboCadRot.SelectedIndex = cadIndex;

                // Clicking anywhere on the main window raises it above the History window.
                HookBringToFront(form);

                // Modeless: the model stays usable (pan, zoom, select) while this window is open.
                if (_owner != null) form.Show(_owner);
                else form.Show();
            }
        }

        // --------------------------------------------------------------------
        // Rotating families to the block angle from the CAD
        // --------------------------------------------------------------------

        private static double NormalizeAngle(double angle)
        {
            angle %= 2 * Math.PI;
            if (angle > Math.PI) angle -= 2 * Math.PI;
            else if (angle <= -Math.PI) angle += 2 * Math.PI;
            return angle;
        }

        private static string DegreesText(double angle, bool signed = false)
        {
            double deg = angle * 180.0 / Math.PI;
            if (signed)
                return $"{(deg >= 0 ? "+" : "")}{deg:F1}°";
            double mod = ((deg % 360.0) + 360.0) % 360.0;
            return $"{mod:F1}°";
        }

        private Dictionary<string, double> LoadRotations()
        {
            var result = new Dictionary<string, double>();
            var data = LoadHistoryData();
            if (data[ProjectKey() + RotationSuffix] is JsonObject obj)
            {
                foreach (var kv in obj)
                {
                    if (kv.Value != null)
                        result[kv.Key] = kv.Value.GetValue<double>();
                }
            }
            return result;
        }

        private void SaveRotation(string blockName, double delta)
        {
            var data = LoadHistoryData();
            var obj = GetOrCreateObject(data, ProjectKey() + RotationSuffix);
            obj[blockName] = delta;
            WriteHistoryData(data);
        }

        private List<ViewPlan> GetPlanViews()
        {
            return new FilteredElementCollector(_doc)
                .OfClass(typeof(ViewPlan))
                .Cast<ViewPlan>()
                .Where(v => !v.IsTemplate && v.GenLevel != null)
                .OrderBy(v => v.GenLevel.Elevation)
                .ThenBy(v => v.Name, StringComparer.CurrentCulture)
                .ToList();
        }

        private int DefaultViewIndex(List<ViewPlan> views)
        {
            var active = _doc.ActiveView;
            int idx = views.FindIndex(v => v.Id.Value == active.Id.Value);
            return idx >= 0 ? idx : 0;
        }

        private static string SkipReason(FamilyInstance instance, bool blockMirrored)
        {
            if (blockMirrored) return "block mirrored in the CAD";
            if (instance.Mirrored || instance.HandFlipped || instance.FacingFlipped) return "family mirrored or flipped";
            if (instance.Pinned) return "family pinned";
            if (instance.Host != null && !(instance.Host is Level)) return "hosted family";
            return null;
        }

        private List<(ElementId InstanceId, double Angle, bool Mirrored)> CollectBlockInstances(string blockName, Level level, Element family)
        {
            var cells = new Dictionary<(int, int), List<(XYZ Point, double Angle, bool Mirrored)>>();
            foreach (var b in _blockData)
            {
                if (b.Name == blockName)
                {
                    var key = (CellCoord(b.Point.X), CellCoord(b.Point.Y));
                    if (!cells.TryGetValue(key, out var list))
                    {
                        list = new List<(XYZ, double, bool)>();
                        cells[key] = list;
                    }
                    list.Add((b.Point, b.Angle, b.Mirrored));
                }
            }

            var familyOfType = new Dictionary<long, long>();
            var found = new Dictionary<long, (ElementId, double, bool)>();
            var collector = new FilteredElementCollector(_doc)
                .OfClass(typeof(FamilyInstance))
                .WherePasses(new ElementLevelFilter(level.Id));

            foreach (FamilyInstance instance in collector)
            {
                if (!(instance.Location is LocationPoint location)) continue;
                ElementId typeId = instance.GetTypeId();
                if (!familyOfType.TryGetValue(typeId.Value, out long famId))
                {
                    var sym = _doc.GetElement(typeId) as FamilySymbol;
                    if (sym == null) continue;
                    famId = sym.Family.Id.Value;
                    familyOfType[typeId.Value] = famId;
                }
                if (famId != family.Id.Value) continue;

                XYZ p = location.Point;
                (double Dist, double Angle, bool Mirrored)? best = null;
                int cx = CellCoord(p.X);
                int cy = CellCoord(p.Y);
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        if (cells.TryGetValue((cx + dx, cy + dy), out var list))
                        {
                            foreach (var (q, angle, mirrored) in list)
                            {
                                if (Math.Abs(q.X - p.X) <= GridCell && Math.Abs(q.Y - p.Y) <= GridCell)
                                {
                                    double dist = Math.Abs(q.X - p.X) + Math.Abs(q.Y - p.Y);
                                    if (!best.HasValue || dist < best.Value.Dist)
                                        best = (dist, angle, mirrored);
                                }
                            }
                        }
                    }
                }

                if (best.HasValue)
                    found[instance.Id.Value] = (instance.Id, best.Value.Angle, best.Value.Mirrored);
            }

            return found.Values.ToList();
        }

        private void RotateInstanceTo(FamilyInstance instance, double targetAngle)
        {
            if (!(instance.Location is LocationPoint location)) return;
            XYZ p = location.Point;
            double delta = NormalizeAngle(targetAngle - location.Rotation);
            if (Math.Abs(delta) > 1e-9)
            {
                Line axis = Line.CreateBound(p, new XYZ(p.X, p.Y, p.Z + 1.0));
                ElementTransformUtils.RotateElement(_doc, instance.Id, axis, delta);
            }
        }

        private (int Rotated, int Already, Dictionary<string, int> Skipped) ApplyRotationBatch(
            List<(ElementId InstanceId, double Angle, bool Mirrored)> pairs, double delta)
        {
            int rotated = 0;
            int already = 0;
            var skipped = new Dictionary<string, int>();

            using (var t = new Transaction(_doc, "CAD to RVT - Adjust rotation"))
            {
                t.Start();
                try
                {
                    foreach (var (elementId, blockAngle, blockMirrored) in pairs)
                    {
                        if (!(_doc.GetElement(elementId) is FamilyInstance instance)) continue;
                        string reason = SkipReason(instance, blockMirrored);
                        if (reason != null)
                        {
                            skipped[reason] = skipped.TryGetValue(reason, out int c) ? c + 1 : 1;
                            continue;
                        }
                        double target = NormalizeAngle(blockAngle + delta);
                        if (instance.Location is LocationPoint loc && Math.Abs(NormalizeAngle(target - loc.Rotation)) <= AngleTolerance)
                        {
                            already++;
                            continue;
                        }
                        RotateInstanceTo(instance, target);
                        rotated++;
                    }
                    t.Commit();
                }
                catch
                {
                    if (t.HasStarted()) t.RollBack();
                    throw;
                }
            }

            return (rotated, already, skipped);
        }

        private static string ReportText(string blockName, double delta, (int Rotated, int Already, Dictionary<string, int> Skipped) report)
        {
            var lines = new List<string>
            {
                $"Block '{blockName}'",
                $"Saved rotation: {DegreesText(delta, true)} (relative to the CAD block angle)",
                $"Rotated now: {report.Rotated}",
                $"Already matching: {report.Already}"
            };
            if (report.Rotated == 0 && report.Already > 0 && report.Skipped.Count == 0)
                lines.Add("Nothing changed: every family already has the saved rotation.");
            int skippedTotal = report.Skipped.Values.Sum();
            if (skippedTotal > 0)
            {
                var detail = report.Skipped.OrderBy(kv => kv.Key).Select(kv => $"{kv.Value} {kv.Key}");
                lines.Add($"Left untouched: {skippedTotal} ({string.Join(", ", detail)})");
            }
            return string.Join("\n", lines);
        }

        private (List<HistoryEntry> Uncalibrated, List<HistoryEntry> Calibrated) RotationCandidates(Level level)
        {
            var mapping = GetStringMap(LoadHistoryData(), ProjectKey());
            var rotations = LoadRotations();
            var pointsByName = new Dictionary<string, List<XYZ>>();
            foreach (var (name, point) in _blocks)
            {
                if (!pointsByName.TryGetValue(name, out var list))
                {
                    list = new List<XYZ>();
                    pointsByName[name] = list;
                }
                list.Add(point);
            }

            var familyValues = new Dictionary<string, long>();
            var familyNames = new Dictionary<string, string>();
            foreach (string name in pointsByName.Keys)
            {
                if (mapping.TryGetValue(name, out string uid) && !string.IsNullOrEmpty(uid))
                {
                    Element element = _doc.GetElement(uid);
                    if (element != null)
                    {
                        familyValues[name] = element.Id.Value;
                        familyNames[name] = element.Name;
                    }
                }
            }

            var grid = BuildInstanceGrid(level, new HashSet<long>(familyValues.Values));
            var uncalibrated = new List<HistoryEntry>();
            var calibrated = new List<HistoryEntry>();

            foreach (string name in familyValues.Keys.OrderBy(n => n, StringComparer.Ordinal))
            {
                int done = pointsByName[name].Count(p => HasInstanceNear(grid, familyValues[name], p));
                if (done == 0) continue;

                string search = $"{name} {familyNames[name]}";
                if (rotations.TryGetValue(name, out double rotDelta))
                {
                    calibrated.Add(new HistoryEntry
                    {
                        DisplayText = $"{name}  —  {done} families  ·  rotation {DegreesText(rotDelta, true)}  ·  {familyNames[name]}",
                        BlockName = name,
                        InfoText = $"Block: {name}\nFamily: {familyNames[name]}\nFamilies in the view: {done}\nSaved difference: {DegreesText(rotDelta, true)}\nClick: reapply or recalibrate",
                        SearchText = search
                    });
                }
                else
                {
                    uncalibrated.Add(new HistoryEntry
                    {
                        DisplayText = $"{name}  —  {done} families  ·  {familyNames[name]}",
                        BlockName = name,
                        InfoText = $"Block: {name}\nFamily: {familyNames[name]}\nFamilies in the view: {done}\nClick to calibrate",
                        SearchText = search
                    });
                }
            }

            _diag = $"blocks with a family: {familyValues.Count} of {pointsByName.Count}"
                + (LastHistoryError != null ? "  |  HISTORY FILE ERROR: " + LastHistoryError : "");
            return (uncalibrated, calibrated);
        }

        private void ActivateView(ViewPlan view)
        {
            if (_doc.ActiveView.Id.Value != view.Id.Value)
                _uidoc.ActiveView = view;
        }

        private void ZoomTo(ViewPlan view, FamilyInstance instance)
        {
            BoundingBoxXYZ box = instance.get_BoundingBox(view);
            if (box == null) return;
            double cx = (box.Min.X + box.Max.X) / 2.0;
            double cy = (box.Min.Y + box.Max.Y) / 2.0;
            double half = Math.Max(Math.Max(box.Max.X - box.Min.X, box.Max.Y - box.Min.Y), 1.0) * 2.5;
            foreach (var uiView in _uidoc.GetOpenUIViews())
            {
                if (uiView.ViewId.Value == view.Id.Value)
                {
                    uiView.ZoomAndCenterRectangle(new XYZ(cx - half, cy - half, box.Min.Z), new XYZ(cx + half, cy + half, box.Min.Z));
                    break;
                }
            }
        }

        private void HighlightInstance(ViewPlan view, FamilyInstance instance)
        {
            var green = new RvtColor(57, 255, 20);
            var settings = new OverrideGraphicSettings();
            settings.SetProjectionLineColor(green);
            settings.SetCutLineColor(green);
            settings.SetProjectionLineWeight(7);

            FillPatternElement solid = new FilteredElementCollector(_doc)
                .OfClass(typeof(FillPatternElement))
                .Cast<FillPatternElement>()
                .FirstOrDefault(p =>
                {
                    var fp = p.GetFillPattern();
                    return fp.IsSolidFill && fp.Target == FillPatternTarget.Drafting;
                });

            if (solid != null)
            {
                settings.SetSurfaceForegroundPatternId(solid.Id);
                settings.SetSurfaceForegroundPatternColor(green);
                settings.SetCutForegroundPatternId(solid.Id);
                settings.SetCutForegroundPatternColor(green);
            }

            view.SetElementOverrides(instance.Id, settings);
        }

        /// <summary>Calibration window. All controls live in grids, so everything scales with the window.</summary>
        private static Form BuildRotator(string title)
        {
            var area = Screen.PrimaryScreen.WorkingArea;
            var form = new Form
            {
                Name = "cadToRvtRotator",
                Text = title,
                FormBorderStyle = FormBorderStyle.SizableToolWindow,
                ClientSize = new Size(380, 480),
                MinimumSize = new Size(320, 420),
                ShowInTaskbar = false,
                AutoScaleMode = AutoScaleMode.None,
                BackColor = Theme.Bg,
                ForeColor = Theme.Text,
                Font = new Font("Segoe UI", 9f),
                StartPosition = FormStartPosition.Manual
            };
            form.Location = new DrawingPoint(area.Left + area.Width - form.Width - 10, area.Top + 40);
            Theme.DarkTitleBar(form);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                Padding = new Padding(12),
                BackColor = Theme.Bg
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 32f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 38f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46f));
            form.Controls.Add(root);

            var info = NewLabel("", 0, 0, 100, 100);
            info.Name = "lblRotInfo";
            info.Dock = DockStyle.Fill;
            info.Font = new Font("Segoe UI", 9.5f);
            root.Controls.Add(info, 0, 0);

            // Large rotate buttons
            var big = MakeGrid(3);
            int col = 0;
            foreach (var (key, text) in new[] { ("ccw", "⟲\n90°"), ("step", "Step\n90°"), ("cw", "⟳\n90°") })
            {
                var button = MakeButton(null, text, 0, 0, 100, 100, key == "step");
                button.Name = "btn_" + key;
                button.Dock = DockStyle.Fill;
                button.Margin = new Padding(3);
                button.Font = new Font("Segoe UI Symbol", key != "step" ? 20f : 16f, FontStyle.Bold);
                big.Controls.Add(button, col++, 0);
            }
            root.Controls.Add(big, 0, 1);

            // Home / -1° / +1°
            var small = MakeGrid(3);
            col = 0;
            foreach (var (key, text) in new[] { ("home", "Home"), ("m1", "−1°"), ("p1", "+1°") })
            {
                var button = MakeButton(null, text, 0, 0, 90, 30);
                button.Name = "btn_" + key;
                button.Dock = DockStyle.Fill;
                button.Margin = new Padding(3, 3, 3, 3);
                small.Controls.Add(button, col++, 0);
            }
            root.Controls.Add(small, 0, 2);

            // Custom angle + Apply
            var angleRow = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = Padding.Empty,
                BackColor = Theme.Bg
            };
            angleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            angleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100f));
            angleRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var txt = MakeTextBox(null, "", 0, 0, 100);
            txt.Name = "txtRotAngle";
            txt.PlaceholderText = "Custom angle (°)";
            txt.Dock = DockStyle.Fill;
            txt.Margin = new Padding(3, 7, 3, 3);
            angleRow.Controls.Add(txt, 0, 0);

            var apply = MakeButton(null, "Apply", 0, 0, 90, 28);
            apply.Name = "btn_apply";
            apply.Dock = DockStyle.Fill;
            apply.Margin = new Padding(3);
            angleRow.Controls.Add(apply, 1, 0);
            root.Controls.Add(angleRow, 0, 3);

            // Accept / Cancel
            var final = MakeGrid(2);
            var accept = MakeButton(null, "Accept (Enter)", 0, 0, 150, 36, true);
            accept.Name = "btn_accept";
            accept.Dock = DockStyle.Fill;
            accept.Margin = new Padding(3, 6, 3, 3);
            final.Controls.Add(accept, 0, 0);
            var cancel = MakeButton(null, "Cancel", 0, 0, 150, 36);
            cancel.Name = "btn_cancel";
            cancel.Dock = DockStyle.Fill;
            cancel.Margin = new Padding(3, 6, 3, 3);
            final.Controls.Add(cancel, 1, 0);
            root.Controls.Add(final, 0, 4);

            return form;
        }

        private bool RunCalibration(string blockName, ViewPlan view, Level level)
        {
            var mapping = GetStringMap(LoadHistoryData(), ProjectKey());
            mapping.TryGetValue(blockName, out string familyUid);
            Element family = !string.IsNullOrEmpty(familyUid) ? _doc.GetElement(familyUid) : null;
            if (family == null)
            {
                Warn($"Block '{blockName}' has no family assigned in the history.", "Calibrate");
                return false;
            }

            var pairs = CollectBlockInstances(blockName, level, family);
            if (pairs.Count == 0)
            {
                Warn($"No families of '{blockName}' were found in the chosen view.", "Calibrate");
                return false;
            }

            var reference = pairs.FirstOrDefault(p => SkipReason(_doc.GetElement(p.InstanceId) as FamilyInstance, p.Mirrored) == null);
            if (reference.InstanceId == null)
            {
                Warn("All families of this block are mirrored, pinned or hosted; they cannot be calibrated safely.", "Calibrate");
                return false;
            }

            ElementId refId = reference.InstanceId;
            double blockAngle = reference.Angle;
            bool accepted = false;
            double finalAngle = 0.0;

            try { ActivateView(view); } catch { }

            using (var group = new TransactionGroup(_doc, "CAD to RVT - Calibrate rotation"))
            {
                group.Start();
                try
                {
                    var instance = (FamilyInstance)_doc.GetElement(refId);
                    using (var t = new Transaction(_doc, "CAD to RVT - Highlight and align"))
                    {
                        t.Start();
                        try
                        {
                            HighlightInstance(view, instance);
                            RotateInstanceTo(instance, blockAngle);
                            t.Commit();
                        }
                        catch
                        {
                            if (t.HasStarted()) t.RollBack();
                            throw;
                        }
                    }

                    ZoomTo(view, instance);
                    _uidoc.RefreshActiveView();

                    using (var form = BuildRotator($"Calibrate: {blockName}"))
                    {
                        double startAngle = blockAngle;

                        void RefreshStepButtons()
                        {
                            FindControl(form, "btn_step").Text = $"Step\n{_rotStep}°";
                            FindControl(form, "btn_ccw").Text = $"⟲\n{_rotStep}°";
                            FindControl(form, "btn_cw").Text = $"⟳\n{_rotStep}°";
                        }

                        double CurrentAngle() => ((LocationPoint)_doc.GetElement(refId).Location).Rotation;

                        void RefreshInfo(string message = "")
                        {
                            double current = CurrentAngle();
                            double clockwise = (((startAngle - current) * 180.0 / Math.PI) % 360.0 + 360.0) % 360.0;
                            string extra = string.IsNullOrEmpty(message) ? "" : "\n" + message;
                            FindControl(form, "lblRotInfo").Text =
                                $"Block: {blockName}\nFamily: {family.Name}\nBlock angle (DWG): {DegreesText(blockAngle)}\nFamily angle: {DegreesText(current)}\nRotation since start: {clockwise:F1}° (clockwise)\nDifference to save: {DegreesText(NormalizeAngle(current - blockAngle), true)}{extra}";
                        }

                        void SetAngle(double target)
                        {
                            try
                            {
                                using (var t2 = new Transaction(_doc, "CAD to RVT - Rotate"))
                                {
                                    t2.Start();
                                    try
                                    {
                                        RotateInstanceTo((FamilyInstance)_doc.GetElement(refId), target);
                                        t2.Commit();
                                    }
                                    catch
                                    {
                                        if (t2.HasStarted()) t2.RollBack();
                                        throw;
                                    }
                                }
                                _uidoc.RefreshActiveView();
                                RefreshInfo();
                            }
                            catch (Exception ex)
                            {
                                RefreshInfo($"Could not rotate: {ex.Message}");
                            }
                        }

                        FindControl(form, "btn_step").Click += (s, e) =>
                        {
                            int idx = Array.IndexOf(RotationSteps, _rotStep);
                            if (idx < 0) idx = Array.IndexOf(RotationSteps, 90);
                            _rotStep = RotationSteps[(idx + 1) % RotationSteps.Length];
                            RefreshStepButtons();
                        };

                        void StepRotate(int sign)
                        {
                            if (_rotStep == 0)
                            {
                                RefreshInfo("The step is 0°: press the center button to choose another.");
                                return;
                            }
                            SetAngle(CurrentAngle() + sign * (_rotStep * Math.PI / 180.0));
                        }

                        FindControl(form, "btn_cw").Click += (s, e) => StepRotate(-1);
                        FindControl(form, "btn_ccw").Click += (s, e) => StepRotate(1);
                        FindControl(form, "btn_home").Click += (s, e) => SetAngle(startAngle);
                        FindControl(form, "btn_m1").Click += (s, e) => SetAngle(CurrentAngle() - (Math.PI / 180.0));
                        FindControl(form, "btn_p1").Click += (s, e) => SetAngle(CurrentAngle() + (Math.PI / 180.0));

                        var txtAngle = (TextBox)FindControl(form, "txtRotAngle");
                        var btnApply = (Button)FindControl(form, "btn_apply");
                        var btnAccept = (Button)FindControl(form, "btn_accept");

                        btnApply.Click += (s, e) =>
                        {
                            if (double.TryParse(txtAngle.Text.Replace(",", "."), NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
                                SetAngle(val * Math.PI / 180.0);
                            else
                                RefreshInfo("Enter the angle in degrees, e.g. 30 or -45.");
                        };

                        btnAccept.Click += (s, e) =>
                        {
                            accepted = true;
                            finalAngle = CurrentAngle();
                            form.Close();
                        };

                        FindControl(form, "btn_cancel").Click += (s, e) => form.Close();
                        txtAngle.GotFocus += (s, e) => form.AcceptButton = btnApply;
                        txtAngle.LostFocus += (s, e) => form.AcceptButton = btnAccept;
                        form.AcceptButton = btnAccept;

                        RefreshStepButtons();
                        RefreshInfo();
                        if (_owner != null) form.ShowDialog(_owner);
                        else form.ShowDialog();
                    }
                }
                catch (Exception ex)
                {
                    Msg.Show(ex.Message, "Error calibrating", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    accepted = false;
                }
                finally
                {
                    group.RollBack();
                }
            }

            if (!accepted) return false;

            double delta = NormalizeAngle(finalAngle - blockAngle);
            try
            {
                var report = ApplyRotationBatch(pairs, delta);
                SaveRotation(blockName, delta);
                _uidoc.RefreshActiveView();
                Msg.Show(ReportText(blockName, delta, report), "Rotation applied", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return true;
            }
            catch (Exception ex)
            {
                Msg.Show(ex.Message, "Error applying", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private bool ReapplyRotation(string blockName, Level level)
        {
            var mapping = GetStringMap(LoadHistoryData(), ProjectKey());
            mapping.TryGetValue(blockName, out string familyUid);
            Element family = !string.IsNullOrEmpty(familyUid) ? _doc.GetElement(familyUid) : null;
            var rotations = LoadRotations();

            if (family == null || !rotations.TryGetValue(blockName, out double delta))
            {
                Warn("This block has no saved calibration.", "Reapply");
                return false;
            }

            var pairs = CollectBlockInstances(blockName, level, family);
            var report = ApplyRotationBatch(pairs, delta);
            _uidoc.RefreshActiveView();
            Msg.Show(ReportText(blockName, delta, report), "Rotation reapplied", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }

        private void RenderRotList(Form form, string listName)
        {
            var (labelName, title) = listName == "lstUncal"
                ? ("lblUncal", "Uncalibrated")
                : ("lblCal", "Calibrated");

            var entries = _rotFull.TryGetValue(listName, out var raw) ? raw : new List<HistoryEntry>();
            string filter = _rotFilters.TryGetValue(listName, out string f) ? f : string.Empty;
            var terms = TextTools.Normalize(filter).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var shown = entries.Where(e => terms.All(t => TextTools.Normalize(e.SearchText).Contains(t))).ToList();

            _rotNames[listName] = shown.Select(e => e.BlockName).ToList();
            _rotInfo[listName] = shown.Select(e => e.InfoText).ToList();
            FillHistoryList(form, listName, labelName, title, shown.Select(e => e.DisplayText).ToList(), entries.Count);
        }
    }
}
