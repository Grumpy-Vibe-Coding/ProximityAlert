using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using UtilityBelt.Service.Views;

namespace ProximityAlert
{
    /// <summary>
    /// Manages ImGui-renderable textures for class icons.
    /// Generates colored circle icons via System.Drawing — no external files needed.
    /// Custom icons: pass a file path to LoadCustom(key, path) and use Get(key) in ImGui.Image().
    /// </summary>
    internal class TextureManager : IDisposable
    {
        private readonly Hud _hud;
        private readonly Dictionary<string, ManagedTexture> _cache = new Dictionary<string, ManagedTexture>();

        // ── Class icon definitions (background color, label letter) ──────────
        private static readonly Dictionary<string, (Color Bg, string Label)> ClassDefs =
            new Dictionary<string, (Color, string)>
            {
                { "Monster",   (Color.FromArgb(210, 55,  55),  "M") },
                { "Npc",       (Color.FromArgb(55,  145, 215), "N") },
                { "Portal",    (Color.FromArgb(135, 55,  215), "P") },
                { "Vendor",    (Color.FromArgb(215, 175, 40),  "V") },
                { "Container", (Color.FromArgb(155, 100, 40),  "C") },
                { "Corpse",    (Color.FromArgb(145, 145, 145), "X") },
                { "Player",    (Color.FromArgb(46,  204, 113), "P") },
                { "Lifestone", (Color.FromArgb(52,  152, 219), "L") },
                { "Door",      (Color.FromArgb(170, 110, 40),  "D") },
                { "CombatPet", (Color.FromArgb(155, 89,  182), "A") },
            };

        private static readonly (Color Bg, string Label) DefaultDef =
            (Color.FromArgb(90, 90, 90), "?");

        private readonly string _iconsDir;

        public TextureManager(Hud hud, string iconsDir)
        {
            _hud      = hud;
            _iconsDir = iconsDir;
            _hud.OnCreateTextures  += OnCreateTextures;
            _hud.OnDestroyTextures += OnDestroyTextures;
            OnCreateTextures(null, EventArgs.Empty);
        }

        /// <summary>Returns the ImGui texture pointer for the given key (class name or icon filename without extension).</summary>
        public IntPtr Get(string key)
        {
            if (_cache.TryGetValue(key, out var t))    return t.TexturePtr;
            if (_cache.TryGetValue("__default", out var d)) return d.TexturePtr;
            return IntPtr.Zero;
        }

        /// <summary>Returns true if a texture with the given key is loaded.</summary>
        public bool Has(string key) => _cache.ContainsKey(key);

        // ── Texture lifecycle ────────────────────────────────────────────────
        private void OnCreateTextures(object sender = null, EventArgs e = null)
        {
            // Protect against native D3D leaks: clean up existing cached textures first
            OnDestroyTextures();

            // Class icons — generated programmatically
            foreach (var kv in ClassDefs)
                _cache[kv.Key] = CreateCircleIcon(kv.Value.Bg, kv.Value.Label);
            _cache["__default"] = CreateCircleIcon(DefaultDef.Bg, DefaultDef.Label);
            _cache["music"] = CreateMusicIcon();

            // Custom icons — scan icons folder (filename without extension = key)
            if (!string.IsNullOrEmpty(_iconsDir) && System.IO.Directory.Exists(_iconsDir))
            {
                foreach (var file in System.IO.Directory.GetFiles(_iconsDir, "*.png"))
                {
                    string key = System.IO.Path.GetFileNameWithoutExtension(file);
                    TryLoadCustom(key, file);
                }
            }
        }

        private void OnDestroyTextures(object sender = null, EventArgs e = null)
        {
            foreach (var t in _cache.Values) try { t?.Dispose(); } catch { }
            _cache.Clear();
        }

        private void TryLoadCustom(string key, string path)
        {
            try
            {
                if (System.IO.File.Exists(path))
                    _cache[key] = new ManagedTexture(path);
            }
            catch (Exception ex) { PluginCore.Log(ex); }
        }

        // ── Icon generation ──────────────────────────────────────────────────
        private static ManagedTexture CreateCircleIcon(Color color, string letter)
        {
            const int S = 18;
            var bmp = new Bitmap(S, S, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode      = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.TextRenderingHint  = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

                // Filled circle
                using (var fill = new SolidBrush(Color.FromArgb(215, color.R, color.G, color.B)))
                    g.FillEllipse(fill, 0, 0, S - 1, S - 1);

                // Dark border
                using (var pen = new Pen(Color.FromArgb(180, 0, 0, 0), 1.2f))
                    g.DrawEllipse(pen, 0.6f, 0.6f, S - 2f, S - 2f);

                // Label
                using (var font = new Font("Arial", 7f, FontStyle.Bold, GraphicsUnit.Point))
                {
                    var sf    = g.MeasureString(letter, font);
                    float lx  = (S - sf.Width)  / 2f;
                    float ly  = (S - sf.Height) / 2f;
                    // Drop shadow
                    g.DrawString(letter, font, Brushes.Black, lx + 0.5f, ly + 0.5f);
                    g.DrawString(letter, font, Brushes.White, lx, ly);
                }
            }
            return new ManagedTexture(bmp);
        }

        private static ManagedTexture CreateMusicIcon()
        {
            const int S = 18;
            var bmp = new Bitmap(S, S, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode      = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

                // Slanted note heads
                using (var brush = new SolidBrush(Color.FromArgb(255, 255, 255))) // White, since tint_col in ImGui will color it!
                {
                    g.FillEllipse(brush, 3, 11, 5, 4);
                    g.FillEllipse(brush, 10, 8, 5, 4);
                }

                // Stems
                using (var pen = new Pen(Color.FromArgb(255, 255, 255), 1.5f))
                {
                    g.DrawLine(pen, 7.2f, 12.5f, 7.2f, 3.5f);
                    g.DrawLine(pen, 14.2f, 9.5f, 14.2f, 0.5f);
                }

                // Slanted connecting beam
                using (var penBeam = new Pen(Color.FromArgb(255, 255, 255), 2.2f))
                {
                    g.DrawLine(penBeam, 7.2f, 4.0f, 14.2f, 1.0f);
                }
            }
            return new ManagedTexture(bmp);
        }

        public void Dispose()
        {
            if (_hud != null)
            {
                _hud.OnCreateTextures  -= OnCreateTextures;
                _hud.OnDestroyTextures -= OnDestroyTextures;
            }
            OnDestroyTextures();
        }
    }
}
