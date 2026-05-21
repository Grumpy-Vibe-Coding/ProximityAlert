using ImGuiNET;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using UtilityBelt.Service;
using UtilityBelt.Service.Lib.ACClientModule;
using UtilityBelt.Service.Views;

namespace ProximityAlert
{
    internal class ProximityHUD : IDisposable
    {
        private readonly Hud           _hud;
        private readonly PluginCore    _plugin;
        private          TextureManager _textures;

        // State
        private string  _newWatchEntry = "";
        private Vector2 _savedPos;
        private Vector2 _savedSize    = new Vector2(200, 300);
        private bool    _prevLocked   = false;
        private bool    _prevCtrl     = false;
        private bool    _firstRender  = true;
        private bool    _showSettings = false;
        private bool    _isResizing   = false;
        private bool    _hasResizedDuringCtrl = false;
        private Vector2 _settingsPos  = new Vector2(300, 300);
        private Vector2 _settingsSize = new Vector2(320, 500);
        private bool    _settingsSizeNeedsApply = true;

        // Expose current position so PluginCore can save it on /pa lock
        public Vector2 SavedPos => _savedPos;


        // Color constants (RGBA Vector4 for ImGuiNET)
        private static readonly Vector4 C_GOLD    = new Vector4(1.00f, 0.80f, 0.26f, 1f);
        private static readonly Vector4 C_CYAN    = new Vector4(0.20f, 0.67f, 0.87f, 1f);
        private static readonly Vector4 C_GREEN   = new Vector4(0.27f, 0.80f, 0.40f, 1f);
        private static readonly Vector4 C_RED     = new Vector4(1.00f, 0.27f, 0.27f, 1f);
        private static readonly Vector4 C_DIM     = new Vector4(0.53f, 0.53f, 0.53f, 1f);
        private static readonly Vector4 C_WATCHED = new Vector4(1.00f, 0.80f, 0.00f, 1f);
        private static readonly Vector4 C_WHITE   = new Vector4(1.00f, 1.00f, 1.00f, 1f);

        public ProximityHUD(PluginCore plugin)
        {
            _plugin   = plugin;
            _hud      = UBService.Huds.CreateHud("ProximityAlert");
            _hud.ShowInBar = true;
            _hud.DontDrawDefaultWindow = true;
            string iconsDir = System.IO.Path.Combine(PluginCore.AssemblyDirectory, "icons");
            _textures = new TextureManager(_hud, iconsDir);
            if (_plugin.HudHeight < 100f)
            {
                _plugin.HudHeight = 294f;
                _plugin.SaveConfig();
            }
            _savedPos = new Vector2(_plugin.HudX, _plugin.HudY);
            _savedSize = new Vector2(_plugin.HudWidth, _plugin.HudHeight);
            _settingsPos = new Vector2(_plugin.SettingsX, _plugin.SettingsY);
            _settingsSize = new Vector2(_plugin.SettingsWidth, _plugin.SettingsHeight);
            _hud.OnRender += OnRender;
        }
        public bool Visible
        {
            get => _hud.Visible;
            set => _hud.Visible = value;
        }
        private void OnRender(object sender, EventArgs e)
        {
            try
            {
                // Self-healing check for corrupted HudHeight (e.g. 36f or too small)
                if (_plugin.HudHeight < 100f)
                {
                    _plugin.HudHeight = 294f;
                    _plugin.SaveConfig();
                    _savedSize.Y = 294f;
                }

                bool locked   = _plugin.Locked;
                bool ctrlHeld = ImGui.GetIO().KeyCtrl;

                bool justUnlocked    = _prevLocked && !locked;
                bool justDropped     = _prevCtrl && !ctrlHeld && locked;
                bool justCtrlPressed = ctrlHeld && !_prevCtrl && locked;

                if (justCtrlPressed)
                {
                    _hasResizedDuringCtrl = false;
                }

                if (justDropped)
                {
                    _plugin.HudX = _savedPos.X;
                    _plugin.HudY = _savedPos.Y;
                    // Only save height if they actually resized while holding Ctrl!
                    // This prevents tapping Ctrl on an empty list from overwriting their preferred height with 36f!
                    if (_hasResizedDuringCtrl && _savedSize.Y >= 100f)
                    {
                        _plugin.HudWidth = _savedSize.X;
                        _plugin.HudHeight = _savedSize.Y;
                    }
                    _plugin.SaveConfig();
                }

                // Determine whether mouse is near the resize corner (bottom-right ~20px)
                bool nearCorner = false;
                if (locked && ctrlHeld)
                {
                    var mouse = ImGui.GetIO().MousePos;
                    const float gripSize = 20f;
                    nearCorner = mouse.X > (_savedPos.X + _savedSize.X - gripSize)
                              && mouse.Y > (_savedPos.Y + _savedSize.Y - gripSize);
                }

                // Resizing state lock
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                {
                    if (nearCorner) _isResizing = true;
                }
                if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
                {
                    _isResizing = false;
                }

                bool isCurrentlyResizing = _isResizing || (nearCorner && ImGui.IsMouseDown(ImGuiMouseButton.Left));
                if (isCurrentlyResizing)
                {
                    _hasResizedDuringCtrl = true;
                }

                // Manual move: apply delta when dragging body (not resize corner)
                if (locked && ctrlHeld && !isCurrentlyResizing && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                    _savedPos += ImGui.GetIO().MouseDelta;

                // 1. Count visible items to calculate dynamic height
                int visibleCount = 0;
                var nearbyList = _plugin.Nearby;
                for (int i = 0; i < nearbyList.Count; i++)
                {
                    var entry = nearbyList[i];
                    bool watched = _plugin.IsWatched(entry.Name);
                    bool whitelisted = _plugin.TrackedClasses.TryGetValue(entry.Class, out bool isClsChecked) && isClsChecked;
                    if (watched || whitelisted)
                    {
                        visibleCount++;
                    }
                }

                // Force position:
                //   Always when locked (no Ctrl) — keeps window frozen
                //   When Ctrl+moving (not resizing) — applies our delta
                //   On transitions (Ctrl press/release, lock/unlock, first render)
                //   NOT when resizing — let ImGui adjust position freely during resize
                bool forcePos = (!ctrlHeld && locked)
                             || (ctrlHeld && locked && !isCurrentlyResizing)
                             || _firstRender || justUnlocked || justDropped || justCtrlPressed;
                if (forcePos) ImGui.SetNextWindowPos(_savedPos, ImGuiCond.Always);

                // Set dynamic auto-grow/collapse height when locked (standard play mode)
                if (locked && !ctrlHeld)
                {
                    float targetHeight;
                    if (visibleCount == 0)
                    {
                        targetHeight = 36f; // Perfect collapsed height for header only!
                    }
                    else
                    {
                        // 20px per item row + 36px header/padding base
                        float calculated = 36f + (visibleCount * 20f);
                        targetHeight = Math.Min(calculated, _plugin.HudHeight);
                    }
                    ImGui.SetNextWindowSize(new Vector2(_savedSize.X, targetHeight), ImGuiCond.Always);
                }
                else if (justCtrlPressed)
                {
                    // Expand back to user's full preferred height when holding Ctrl to configure/resize!
                    ImGui.SetNextWindowSize(new Vector2(_savedSize.X, _plugin.HudHeight), ImGuiCond.Always);
                }
                else if (_firstRender)
                {
                    ImGui.SetNextWindowSize(_savedSize, ImGuiCond.Always);
                }

                if (_firstRender && _plugin.IsFirstTimeLoad)
                {
                    Vector2 displaySize = ImGui.GetIO().DisplaySize;
                    if (displaySize.X > 100 && displaySize.Y > 100)
                    {
                        _savedPos = new Vector2(
                            (displaySize.X - _savedSize.X) / 2f,
                            (displaySize.Y - _savedSize.Y) / 2f
                        );
                        _plugin.HudX = _savedPos.X;
                        _plugin.HudY = _savedPos.Y;
                        _plugin.IsFirstTimeLoad = false;
                        _plugin.SaveConfig();
                    }
                }

                _firstRender = false;
                _prevLocked  = locked;
                _prevCtrl    = ctrlHeld;

                // Flags — NoTitleBar always; Ctrl held removes NoResize for grip
                ImGuiWindowFlags flags;
                if (locked && ctrlHeld)
                    flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove;
                else if (locked)
                    flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize;
                else
                    flags = ImGuiWindowFlags.None;

                bool open = true;
                if (!ImGui.Begin("##PAWin", ref open, flags)) { ImGui.End(); return; }

                // After Begin: always track size (for corner detection next frame)
                // Track position only during resize (ImGui may shift pos) or when unlocked
                _savedSize = ImGui.GetWindowSize();
                if (nearCorner || !locked)
                    _savedPos = ImGui.GetWindowPos();

                // Save on Ctrl release while locked - handled at top of frame to prevent size-collapse snap race conditions

                // Save on mouse release while unlocked (draggable / resizable)
                if (!locked && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
                {
                    if (Math.Abs(_plugin.HudX - _savedPos.X) > 1f ||
                        Math.Abs(_plugin.HudY - _savedPos.Y) > 1f ||
                        Math.Abs(_plugin.HudWidth - _savedSize.X) > 1f ||
                        Math.Abs(_plugin.HudHeight - _savedSize.Y) > 1f)
                    {
                        _plugin.HudX = _savedPos.X;
                        _plugin.HudY = _savedPos.Y;
                        _plugin.HudWidth = _savedSize.X;
                        _plugin.HudHeight = _savedSize.Y;
                        _plugin.SaveConfig();
                    }
                }

                RenderNearbyTab();

                ImGui.End();


                // Settings popup — separate floating window
                if (_showSettings)
                {
                    if (_settingsSizeNeedsApply)
                    {
                        ImGui.SetNextWindowPos(_settingsPos, ImGuiCond.Always);
                        ImGui.SetNextWindowSize(_settingsSize, ImGuiCond.Always);
                        _settingsSizeNeedsApply = false;
                    }
                    else
                    {
                        ImGui.SetNextWindowPos(_settingsPos, ImGuiCond.Appearing);
                        ImGui.SetNextWindowSize(_settingsSize, ImGuiCond.Appearing);
                    }

                    if (ImGui.Begin("PA Settings##pasettings", ref _showSettings))
                    {
                        RenderSettingsTab();

                        var currentPos = ImGui.GetWindowPos();
                        var currentSize = ImGui.GetWindowSize();
                        if (Math.Abs(_settingsPos.X - currentPos.X) > 1f ||
                            Math.Abs(_settingsPos.Y - currentPos.Y) > 1f ||
                            Math.Abs(_settingsSize.X - currentSize.X) > 1f ||
                            Math.Abs(_settingsSize.Y - currentSize.Y) > 1f)
                        {
                            _settingsPos = currentPos;
                            _settingsSize = currentSize;
                            _plugin.SettingsX = _settingsPos.X;
                            _plugin.SettingsY = _settingsPos.Y;
                            _plugin.SettingsWidth = _settingsSize.X;
                            _plugin.SettingsHeight = _settingsSize.Y;
                            _plugin.SaveConfig();
                        }
                    }
                    ImGui.End();
                }
            }
            catch (Exception ex) { PluginCore.Log(ex); }
        }

        // ── Nearby Tab ────────────────────────────────────────────────────────
        private void RenderNearbyTab()
        {
            float listH = ImGui.GetContentRegionAvail().Y;
            int cols = 2;
            if (_plugin.ShowIcons) cols++;
            if (_plugin.ShowDistance) cols++;
            int removeId = 0;

            // ScrollY enables header freeze; ScrollbarSize=1f makes the bar invisible without crashing
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 1f);
            var tflags = ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.RowBg;
            if (ImGui.BeginTable("##patable", cols, tflags, new Vector2(0, listH)))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                if (_plugin.ShowIcons)
                    ImGui.TableSetupColumn("",     ImGuiTableColumnFlags.WidthFixed,   22);
                ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch, 1f);
                if (_plugin.ShowDistance)
                    ImGui.TableSetupColumn("Dist", ImGuiTableColumnFlags.WidthFixed,   52);
                ImGui.TableSetupColumn("",     ImGuiTableColumnFlags.WidthFixed,   20);

                // Manual header row — settings icon in last column
                ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
                if (_plugin.ShowIcons) ImGui.TableNextColumn(); // skip icon header
                ImGui.TableNextColumn();
                ImGui.PushStyleColor(ImGuiCol.Text, C_DIM);
                ImGui.Text("Name");
                if (_plugin.ShowDistance)
                {
                    ImGui.TableNextColumn();
                    ImGui.Text("Dist");
                }
                ImGui.PopStyleColor();
                ImGui.TableNextColumn();
                var settPtr = _textures.Get("settings");
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(2, 2));
                if (settPtr != IntPtr.Zero)
                {
                    if (ImGui.ImageButton("##sett", settPtr, new Vector2(12, 12)))
                        _showSettings = !_showSettings;
                }
                else
                {
                    if (ImGui.SmallButton("S##sett")) _showSettings = !_showSettings;
                }
                ImGui.PopStyleVar();
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Settings");

                var delPtr = _textures.Get("delete");
                var nearbyList = _plugin.Nearby;
                for (int i = 0; i < nearbyList.Count; i++)
                {
                    var entry = nearbyList[i];
                    bool watched = _plugin.IsWatched(entry.Name);
                    bool whitelisted = _plugin.TrackedClasses.TryGetValue(entry.Class, out bool isClsChecked) && isClsChecked;
                    bool shouldShow = watched || whitelisted;
                    if (!shouldShow) continue;

                    bool isSel = (entry.Id == _plugin.SelectedId);
                    ImGui.TableNextRow();

                    // Type icon (optional)
                    if (_plugin.ShowIcons)
                    {
                        ImGui.TableNextColumn();
                        var iconPtr = _textures.Get(entry.Class);
                        if (iconPtr != IntPtr.Zero)
                        {
                            ImGui.Image(iconPtr, new Vector2(18, 18));
                            if (ImGui.IsItemHovered()) ImGui.SetTooltip(entry.Class);
                        }
                        else
                        {
                            var clsColor = entry.Class == "Monster" ? C_RED
                                         : entry.Class == "Npc"     ? C_CYAN
                                         : C_GOLD;
                            ImGui.PushStyleColor(ImGuiCol.Text, clsColor);
                            ImGui.Text(entry.Class.Length > 3 ? entry.Class.Substring(0, 3) : entry.Class);
                            ImGui.PopStyleColor();
                        }
                    }

                    // Name
                    ImGui.TableNextColumn();
                    var nameColor = entry.Watched ? C_WATCHED
                                  : isSel        ? C_GREEN
                                  : GetClassColor(entry.Class);
                    ImGui.PushStyleColor(ImGuiCol.Text, nameColor);
                    if (ImGui.Selectable($"{entry.Name}##s{entry.Id}", isSel,
                            ImGuiSelectableFlags.None, new Vector2(0, 0)))
                        _plugin.SelectTarget(entry.Id);
                    ImGui.PopStyleColor();

                    // Distance
                    if (_plugin.ShowDistance)
                    {
                        ImGui.TableNextColumn();
                        ImGui.PushStyleColor(ImGuiCol.Text, isSel ? C_GREEN : C_DIM);
                        ImGui.Text($"{entry.Dist:F1}m");
                        ImGui.PopStyleColor();
                    }

                    // Delete
                    ImGui.TableNextColumn();
                    ImGui.PushID(entry.Id);
                    if (delPtr != IntPtr.Zero)
                    {
                        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(2, 2));
                        ImGui.ImageButton("##del", delPtr, new Vector2(12, 12));
                        ImGui.PopStyleVar();
                    }
                    else
                        ImGui.SmallButton("X##del");
                    if (ImGui.IsItemClicked()) removeId = entry.Id;
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Remove from list");
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
            ImGui.PopStyleVar(); // ScrollbarSize
            if (removeId != 0) _plugin.RemoveFromNearby(removeId);
        }

        // ── Settings Tab ──────────────────────────────────────────────────────
        private void RenderSettingsTab()
        {
            float availH = ImGui.GetContentRegionAvail().Y - 35;
            if (availH < 100) availH = 100;

            if (ImGui.BeginTabBar("##sett_tabs_v2"))
            {
                if (ImGui.BeginTabItem("Watch List"))
                {
                    if (ImGui.BeginChild("##tab_watchlist", new Vector2(0, availH), false))
                    {
                        RenderWatchListTab();
                        ImGui.EndChild();
                    }
                    ImGui.EndTabItem();
                }



                if (ImGui.BeginTabItem("Display"))
                {
                    if (ImGui.BeginChild("##tab_objclasses", new Vector2(0, availH), false))
                    {
                        RenderObjectClassesTab();
                        ImGui.EndChild();
                    }
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem("3D Indicators"))
                {
                    if (ImGui.BeginChild("##tab_linearrow", new Vector2(0, availH), false))
                    {
                        RenderLineArrowTab();
                        ImGui.EndChild();
                    }
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem("General"))
                {
                    if (ImGui.BeginChild("##tab_actions", new Vector2(0, availH), false))
                    {
                        RenderGeneralTab();
                        ImGui.EndChild();
                    }
                    ImGui.EndTabItem();
                }

                ImGui.EndTabBar();
            }

            ImGui.Separator();
            ImGui.Spacing();
        }

        private void RenderObjectClassesTab()
        {
            ImGui.Spacing();
            // ── Scanner ────────────────────────────────────────────────────────
            ImGui.PushStyleColor(ImGuiCol.Text, C_GOLD);
            ImGui.Text("Scanner Categories");
            ImGui.PopStyleColor();
            ImGui.Separator();




            // Row 2: Enable All, Disable All & Range Slider all side-by-side
            if (ImGui.Button("Enable All##enableallclasses", new Vector2(75, 22)))
            {
                var keys = new List<string>(_plugin.TrackedClasses.Keys);
                foreach (var k in keys)
                {
                    _plugin.TrackedClasses[k] = true;
                }
                _plugin.SaveConfig();
                _plugin.DoScan();
            }

            ImGui.SameLine(0, 5);

            if (ImGui.Button("Disable All##disableallclasses", new Vector2(75, 22)))
            {
                var keys = new List<string>(_plugin.TrackedClasses.Keys);
                foreach (var k in keys)
                {
                    _plugin.TrackedClasses[k] = false;
                }
                _plugin.SaveConfig();
                _plugin.DoScan();
            }

            ImGui.SameLine(0, 5);

            float maxDist = _plugin.MaxDist;
            ImGui.SetNextItemWidth(180);
            if (ImGui.SliderFloat("##maxdist", ref maxDist, 10f, 500f, "Range: %.0f m"))
            {
                _plugin.MaxDist = maxDist;
                _plugin.SaveConfig();
                _plugin.DoScan();
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            // Common Classes
            var commonClasses = new[] { "Monster", "Player", "Npc", "Lifestone", "Vendor", "Door", "Container", "CombatPet", "Corpse", "Portal" };
            
            if (ImGui.BeginTable("##common_classes_table", 6, ImGuiTableFlags.None))
            {
                ImGui.TableSetupColumn("##cb_l", ImGuiTableColumnFlags.WidthFixed, 20);
                ImGui.TableSetupColumn("##ic_l", ImGuiTableColumnFlags.WidthFixed, 22);
                ImGui.TableSetupColumn("##nm_l", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn("##cb_r", ImGuiTableColumnFlags.WidthFixed, 20);
                ImGui.TableSetupColumn("##ic_r", ImGuiTableColumnFlags.WidthFixed, 22);
                ImGui.TableSetupColumn("##nm_r", ImGuiTableColumnFlags.WidthStretch, 1f);

                for (int i = 0; i < commonClasses.Length; i += 2)
                {
                    ImGui.TableNextRow();

                    // Left Column
                    string leftCls = commonClasses[i];
                    bool leftEnabled = false;
                    _plugin.TrackedClasses.TryGetValue(leftCls, out leftEnabled);

                    ImGui.TableNextColumn();
                    if (ImGui.Checkbox($"##cb_{leftCls}", ref leftEnabled))
                    {
                        _plugin.TrackedClasses[leftCls] = leftEnabled;
                        _plugin.SaveConfig();
                        _plugin.DoScan();
                    }

                    ImGui.TableNextColumn();
                    var leftIcon = _textures.Get(leftCls);
                    if (leftIcon != IntPtr.Zero)
                        ImGui.Image(leftIcon, new Vector2(16, 16));

                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.Text(leftCls);

                    // Right Column
                    if (i + 1 < commonClasses.Length)
                    {
                        string rightCls = commonClasses[i + 1];
                        bool rightEnabled = false;
                        _plugin.TrackedClasses.TryGetValue(rightCls, out rightEnabled);

                        ImGui.TableNextColumn();
                        if (ImGui.Checkbox($"##cb_{rightCls}", ref rightEnabled))
                        {
                            _plugin.TrackedClasses[rightCls] = rightEnabled;
                            _plugin.SaveConfig();
                            _plugin.DoScan();
                        }

                        ImGui.TableNextColumn();
                        var rightIcon = _textures.Get(rightCls);
                        if (rightIcon != IntPtr.Zero)
                            ImGui.Image(rightIcon, new Vector2(16, 16));

                        ImGui.TableNextColumn();
                        ImGui.AlignTextToFramePadding();
                        ImGui.Text(rightCls);
                    }
                    else
                    {
                        ImGui.TableNextColumn();
                        ImGui.TableNextColumn();
                        ImGui.TableNextColumn();
                    }
                }
                ImGui.EndTable();
            }

            ImGui.Spacing();
            ImGui.Spacing();

            // Advanced Classes Collapsing Header
            if (ImGui.CollapsingHeader("Advanced / Drops##adv_classes_header"))
            {
                ImGui.Spacing();

                // Collect and sort advanced classes
                var advancedClasses = new List<string>();
                foreach (var cls in _plugin.TrackedClasses.Keys)
                {
                    if (Array.IndexOf(commonClasses, cls) == -1)
                        advancedClasses.Add(cls);
                }
                advancedClasses.Sort();

                if (ImGui.BeginTable("##adv_classes_table", 6, ImGuiTableFlags.None))
                {
                    ImGui.TableSetupColumn("##cb_l", ImGuiTableColumnFlags.WidthFixed, 20);
                    ImGui.TableSetupColumn("##ic_l", ImGuiTableColumnFlags.WidthFixed, 22);
                    ImGui.TableSetupColumn("##nm_l", ImGuiTableColumnFlags.WidthStretch, 1f);
                    ImGui.TableSetupColumn("##cb_r", ImGuiTableColumnFlags.WidthFixed, 20);
                    ImGui.TableSetupColumn("##ic_r", ImGuiTableColumnFlags.WidthFixed, 22);
                    ImGui.TableSetupColumn("##nm_r", ImGuiTableColumnFlags.WidthStretch, 1f);

                    for (int i = 0; i < advancedClasses.Count; i += 2)
                    {
                        ImGui.TableNextRow();

                        // Left Column
                        string leftCls = advancedClasses[i];
                        bool leftEnabled = false;
                        _plugin.TrackedClasses.TryGetValue(leftCls, out leftEnabled);

                        ImGui.TableNextColumn();
                        if (ImGui.Checkbox($"##cb_{leftCls}", ref leftEnabled))
                        {
                            _plugin.TrackedClasses[leftCls] = leftEnabled;
                            _plugin.SaveConfig();
                            _plugin.DoScan();
                        }

                        ImGui.TableNextColumn();
                        var leftIcon = _textures.Get(leftCls);
                        if (leftIcon != IntPtr.Zero)
                            ImGui.Image(leftIcon, new Vector2(16, 16));

                        ImGui.TableNextColumn();
                        ImGui.AlignTextToFramePadding();
                        ImGui.Text(leftCls);

                        // Right Column
                        if (i + 1 < advancedClasses.Count)
                        {
                            string rightCls = advancedClasses[i + 1];
                            bool rightEnabled = false;
                            _plugin.TrackedClasses.TryGetValue(rightCls, out rightEnabled);

                            ImGui.TableNextColumn();
                            if (ImGui.Checkbox($"##cb_{rightCls}", ref rightEnabled))
                            {
                                _plugin.TrackedClasses[rightCls] = rightEnabled;
                                _plugin.SaveConfig();
                                _plugin.DoScan();
                            }

                            ImGui.TableNextColumn();
                            var rightIcon = _textures.Get(rightCls);
                            if (rightIcon != IntPtr.Zero)
                                ImGui.Image(rightIcon, new Vector2(16, 16));

                            ImGui.TableNextColumn();
                            ImGui.AlignTextToFramePadding();
                            ImGui.Text(rightCls);
                        }
                        else
                        {
                            ImGui.TableNextColumn();
                            ImGui.TableNextColumn();
                            ImGui.TableNextColumn();
                        }
                    }
                    ImGui.EndTable();
                }
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            // ── UI Settings ────────────────────────────────────────────────────
            ImGui.PushStyleColor(ImGuiCol.Text, C_GOLD);
            ImGui.Text("UI Settings");
            ImGui.PopStyleColor();
            ImGui.Separator();
            ImGui.Spacing();

            bool showIcons = _plugin.ShowIcons;
            if (showIcons) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.06f, 0.17f, 0.06f, 1f));
            if (ImGui.Button(showIcons ? "Icons: ON##si" : "Icons: OFF##si", new Vector2(95, 22)))
            {
                _plugin.ShowIcons = !_plugin.ShowIcons;
                _plugin.SaveConfig();
            }
            if (showIcons) ImGui.PopStyleColor();

            ImGui.SameLine(0, 10);

            bool showDist = _plugin.ShowDistance;
            if (showDist) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.06f, 0.17f, 0.06f, 1f));
            if (ImGui.Button(showDist ? "Distance: ON##sd" : "Distance: OFF##sd", new Vector2(110, 22)))
            {
                _plugin.ShowDistance = !_plugin.ShowDistance;
                _plugin.SaveConfig();
            }
            if (showDist) ImGui.PopStyleColor();
        }

        private void RenderLineArrowTab()
        {
            ImGui.Spacing();
            // ── Target Line ────────────────────────────────────────────────────
            ImGui.PushStyleColor(ImGuiCol.Text, C_GOLD);
            ImGui.Text("Target Lines");
            ImGui.PopStyleColor();
            ImGui.Separator();
            ImGui.Spacing();

            bool showLine = _plugin.ShowLine;
            if (showLine) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.06f, 0.17f, 0.06f, 1f));
            if (ImGui.Button(showLine ? "Line: ON##sl" : "Line: OFF##sl", new Vector2(110, 22)))
            {
                _plugin.ShowLine = !_plugin.ShowLine;
                _plugin.SaveConfig();
            }
            if (showLine) ImGui.PopStyleColor();

            if (_plugin.ShowLine)
            {
                ImGui.Spacing();
                float arcH = _plugin.ArcHeight;
                if (SliderWithButtons("ah", "Arc Height", ref arcH, 0.0f, 0.5f, 0.01f, "%.2f"))
                {
                    _plugin.ArcHeight = arcH;
                    _plugin.SaveConfig();
                }

                ImGui.Spacing();
                float lw = _plugin.LineWidth;
                if (SliderWithButtons("lw", "Width", ref lw, 0.1f, 5.0f, 0.1f, "%.1f"))
                {
                    _plugin.LineWidth = lw;
                    _plugin.SaveConfig();
                }

                ImGui.Spacing();
                ImGui.PushStyleColor(ImGuiCol.Text, C_CYAN);
                ImGui.Text("Line Color Presets:");
                ImGui.PopStyleColor();
                uint lineColor = _plugin.LineColor;
                RenderColorPresets("lc", ref lineColor);
                if (lineColor != _plugin.LineColor)
                {
                    _plugin.LineColor = lineColor;
                    _plugin.SaveConfig();
                }

                ImGui.Spacing();
                // Custom Color Picker
                uint customLineColor = _plugin.LineColor;
                if (ColorPicker("Custom Color##cp_line", ref customLineColor))
                {
                    _plugin.LineColor = customLineColor;
                    _plugin.SaveConfig();
                }
            }

            ImGui.Spacing();
            ImGui.Separator();

            // ── Shape Indicator ─────────────────────────────────────────────────
            ImGui.PushStyleColor(ImGuiCol.Text, C_GOLD);
            ImGui.Text("Target Shapes");
            ImGui.PopStyleColor();
            ImGui.Separator();
            ImGui.Spacing();

            bool showArrow = _plugin.ShowArrow;
            if (showArrow) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.06f, 0.17f, 0.06f, 1f));
            if (ImGui.Button(showArrow ? "Shape: ON##sa" : "Shape: OFF##sa", new Vector2(110, 22)))
            {
                _plugin.ShowArrow = !_plugin.ShowArrow;
                _plugin.SaveConfig();
            }
            if (showArrow) ImGui.PopStyleColor();

            if (_plugin.ShowArrow)
            {
                ImGui.Spacing();
                ImGui.PushStyleColor(ImGuiCol.Text, C_CYAN);
                ImGui.Text("Shape:");
                ImGui.PopStyleColor();
                ImGui.SameLine();
                RenderShapePicker();

                ImGui.Spacing();
                float arrowScale = _plugin.ArrowScale;
                if (SliderWithButtons("as", "Scale", ref arrowScale, 0.1f, 10.0f, 0.1f, "%.1f"))
                {
                    _plugin.ArrowScale = arrowScale;
                    _plugin.SaveConfig();
                }

                ImGui.Spacing();
                ImGui.PushStyleColor(ImGuiCol.Text, C_CYAN);
                ImGui.Text("Shape Color Presets:");
                ImGui.PopStyleColor();
                uint arrowColor = _plugin.ArrowColor;
                RenderColorPresets("ac", ref arrowColor);
                if (arrowColor != _plugin.ArrowColor)
                {
                    _plugin.ArrowColor = arrowColor;
                    _plugin.SaveConfig();
                }

                ImGui.Spacing();
                // Custom Color Picker
                uint customArrowColor = _plugin.ArrowColor;
                if (ColorPicker("Custom Color##cp_arrow", ref customArrowColor))
                {
                    _plugin.ArrowColor = customArrowColor;
                    _plugin.SaveConfig();
                }
            }
        }



        private void RenderWatchListTab()
        {
            ImGui.Spacing();
            // ── Watch List ─────────────────────────────────────────────────────
            ImGui.PushStyleColor(ImGuiCol.Text, C_GOLD);
            ImGui.Text("Watch List");
            ImGui.PopStyleColor();

            // Calculate right-alignment coordinate dynamically with overlap guard
            float totalWidth = ImGui.GetWindowWidth();
            float padding = ImGui.GetStyle().WindowPadding.X;
            float scrollbarWidth = 12f;
            float buttonsWidth = 158f;
            float targetPos = totalWidth - buttonsWidth - padding - scrollbarWidth;

            float titleWidth = ImGui.GetItemRectSize().X;
            if (targetPos > titleWidth + 15f)
            {
                ImGui.SameLine(targetPos);
            }
            else
            {
                ImGui.SameLine(0, 10);
            }

            ImGui.TextDisabled("Sort:");
            ImGui.SameLine(0, 4);

            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(2, 1));
            if (ImGui.SmallButton("A-Z"))
            {
                var sorted = _plugin.WatchList
                    .OrderBy(x => _plugin.PriorityWatchList.Contains(x) ? 0 : 1)
                    .ThenBy(PluginCore.CleanNameForSort, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                _plugin.WatchList.Clear();
                foreach (var item in sorted) _plugin.WatchList.Add(item);
                _plugin.SaveConfig();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Sort alphabetically from A to Z (Priority targets stay at the top)");

            ImGui.SameLine(0, 4);
            if (ImGui.SmallButton("Z-A"))
            {
                var sorted = _plugin.WatchList
                    .OrderBy(x => _plugin.PriorityWatchList.Contains(x) ? 0 : 1)
                    .ThenByDescending(PluginCore.CleanNameForSort, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                _plugin.WatchList.Clear();
                foreach (var item in sorted) _plugin.WatchList.Add(item);
                _plugin.SaveConfig();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Sort alphabetically from Z to A (Priority targets stay at the top)");

            ImGui.SameLine(0, 4);
            if (ImGui.SmallButton("Alert"))
            {
                var sorted = _plugin.WatchList.OrderBy(x => {
                    if (_plugin.PriorityWatchList.Contains(x)) return 0;
                    if (_plugin.MutedWatchList.Contains(x)) return 2;
                    return 1;
                }).ThenBy(PluginCore.CleanNameForSort, StringComparer.OrdinalIgnoreCase).ToList();
                _plugin.WatchList.Clear();
                foreach (var item in sorted) _plugin.WatchList.Add(item);
                _plugin.SaveConfig();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Sort by alert level (Priority first, then Normal, then Muted last)");

            ImGui.SameLine(0, 4);
            if (ImGui.SmallButton("Type"))
            {
                var sorted = _plugin.WatchList
                    .OrderBy(x => _plugin.PriorityWatchList.Contains(x) ? 0 : 1)
                    .ThenBy(x => {
                        bool isRegex = x.Contains("^") || x.Contains("$") || x.Contains(".*") || x.Contains("|");
                        return isRegex ? 0 : 1;
                    })
                    .ThenBy(PluginCore.CleanNameForSort, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                _plugin.WatchList.Clear();
                foreach (var item in sorted) _plugin.WatchList.Add(item);
                _plugin.SaveConfig();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Sort by pattern type with Regex first (Priority targets stay at the top)");
            ImGui.PopStyleVar();

            ImGui.Separator();
            ImGui.Spacing();

            var delPtr = _textures.Get("delete");
            var soundPtr = _textures.Get("sound");
            var eyePtr = _textures.Get("eye");
            var musicPtr = _textures.Get("music");
            string toRemove = null;

            // Reserve 70px height for the bottom "Add" inputs and help button
            float tableH = ImGui.GetContentRegionAvail().Y - 70f;
            if (tableH < 50f) tableH = 50f;

            var wtFlags = ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY;
            if (ImGui.BeginTable("##watchtable", 5, wtFlags, new Vector2(0, tableH)))
            {
                ImGui.TableSetupColumn("Name",     ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn("Order",    ImGuiTableColumnFlags.WidthFixed,   62);
                ImGui.TableSetupColumn("",         ImGuiTableColumnFlags.WidthFixed,   24);
                ImGui.TableSetupColumn("",         ImGuiTableColumnFlags.WidthFixed,   24);
                ImGui.TableSetupColumn("",         ImGuiTableColumnFlags.WidthFixed,   24);

                foreach (var name in _plugin.WatchList.ToArray())
                {
                    ImGui.TableNextRow();

                    // Column 1: Name
                    ImGui.TableNextColumn();
                    ImGui.PushStyleColor(ImGuiCol.Text, C_WATCHED);
                    ImGui.AlignTextToFramePadding();
                    ImGui.Text(name);
                    ImGui.PopStyleColor();

                    // Column 2: Reordering (T, Up, Down)
                    ImGui.TableNextColumn();
                    ImGui.PushID("order_" + name);
                    ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(1, 1));
                    ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(2, 0));

                    int idx = _plugin.WatchList.IndexOf(name);
                    bool isFirst = (idx == 0);
                    bool isLast = (idx == _plugin.WatchList.Count - 1);

                    // Send to Top (T)
                    if (isFirst)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.15f, 0.15f, 0.15f, 0.40f));
                        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.15f, 0.15f, 0.15f, 0.40f));
                        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.15f, 0.15f, 0.15f, 0.40f));
                        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.50f, 0.50f, 0.50f, 0.40f));
                        ImGui.Button("T##top", new Vector2(16, 16));
                        ImGui.PopStyleColor(4);
                    }
                    else
                    {
                        if (ImGui.Button("T##top", new Vector2(16, 16)))
                        {
                            _plugin.MoveWatchItemToTop(name);
                        }
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Move to absolute top of list");
                    }

                    ImGui.SameLine();

                    // Up Arrow
                    if (isFirst)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.15f, 0.15f, 0.15f, 0.40f));
                        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.15f, 0.15f, 0.15f, 0.40f));
                        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.15f, 0.15f, 0.15f, 0.40f));
                        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.50f, 0.50f, 0.50f, 0.40f));
                        ImGui.ArrowButton("##up", ImGuiDir.Up);
                        ImGui.PopStyleColor(4);
                    }
                    else
                    {
                        if (ImGui.ArrowButton("##up", ImGuiDir.Up))
                        {
                            _plugin.MoveWatchItem(name, -1);
                        }
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Move one slot up");
                    }

                    ImGui.SameLine();

                    // Down Arrow
                    if (isLast)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.15f, 0.15f, 0.15f, 0.40f));
                        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.15f, 0.15f, 0.15f, 0.40f));
                        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.15f, 0.15f, 0.15f, 0.40f));
                        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.50f, 0.50f, 0.50f, 0.40f));
                        ImGui.ArrowButton("##down", ImGuiDir.Down);
                        ImGui.PopStyleColor(4);
                    }
                    else
                    {
                        if (ImGui.ArrowButton("##down", ImGuiDir.Down))
                        {
                            _plugin.MoveWatchItem(name, 1);
                        }
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Move one slot down");
                    }

                    ImGui.PopStyleVar(2);
                    ImGui.PopID();

                    // Column 3: Priority Toggle (Eye)
                    ImGui.TableNextColumn();
                    ImGui.PushID("priority_" + name);
                    bool hasPriority = _plugin.PriorityWatchList.Contains(name);
                    if (eyePtr != IntPtr.Zero)
                    {
                        var tint = hasPriority ? new Vector4(1.00f, 1.00f, 1.00f, 1.00f) : new Vector4(1.00f, 1.00f, 1.00f, 0.30f);
                        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(2, 2));
                        if (ImGui.ImageButton("##togglepriority", eyePtr, new Vector2(12, 12), Vector2.Zero, Vector2.One, Vector4.Zero, tint))
                        {
                            if (hasPriority)
                                _plugin.PriorityWatchList.Remove(name);
                            else
                                _plugin.PriorityWatchList.Add(name);
                            _plugin.AutoSortWatchList();
                            _plugin.SaveConfig();
                            _plugin.SortByDist(); // Instant sort!
                        }
                        ImGui.PopStyleVar();
                    }
                    else
                    {
                        if (ImGui.SmallButton(hasPriority ? "Pri" : "Norm"))
                        {
                            if (hasPriority)
                                _plugin.PriorityWatchList.Remove(name);
                            else
                                _plugin.PriorityWatchList.Add(name);
                            _plugin.AutoSortWatchList();
                            _plugin.SaveConfig();
                            _plugin.SortByDist(); // Instant sort!
                        }
                    }
                    if (ImGui.IsItemHovered()) 
                         ImGui.SetTooltip(hasPriority ? "Priority watched. Always at top of HUD. Click to make normal." : "Normal watched. Click to make priority (always at top of HUD).");
                    ImGui.PopID();

                    // Column 4: Unified Sound Config (🎵 note popup)
                    ImGui.TableNextColumn();
                    ImGui.PushID("customsound_" + name);
                    bool soundMuted = _plugin.MutedWatchList.Contains(name);
                    bool hasCustomSound = _plugin.CustomSoundMap.TryGetValue(name, out string customWav) && !string.IsNullOrWhiteSpace(customWav);
                    
                    Vector4 tintColor;
                    if (soundMuted)
                        tintColor = new Vector4(1.00f, 0.27f, 0.27f, 0.40f); // Dimmed Red
                    else
                        tintColor = new Vector4(1.00f, 1.00f, 1.00f, 1.00f); // Standard White

                    bool openSoundPopup = false;
                    ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(2, 2));
                    if (musicPtr != IntPtr.Zero)
                    {
                        if (ImGui.ImageButton("##togglesoundpath", musicPtr, new Vector2(12, 12), Vector2.Zero, Vector2.One, Vector4.Zero, tintColor))
                        {
                            openSoundPopup = true;
                        }
                    }
                    else
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, tintColor);
                        if (ImGui.Button("Snd##togglesoundpath", new Vector2(20, 18)))
                        {
                            openSoundPopup = true;
                        }
                        ImGui.PopStyleColor();
                    }
                    ImGui.PopStyleVar();

                    if (ImGui.IsItemHovered())
                    {
                        if (soundMuted)
                            ImGui.SetTooltip("Sound is MUTED for this target.\nClick to configure or unmute.");
                        else if (hasCustomSound)
                            ImGui.SetTooltip($"Custom sound active:\n{customWav}\nClick to change, test, or mute.");
                        else
                            ImGui.SetTooltip("Default sound active (uses global alert).\nClick to configure custom WAV or mute.");
                    }

                    if (openSoundPopup)
                    {
                        ImGui.OpenPopup("sound_popup_" + name);
                    }

                    if (ImGui.BeginPopup("sound_popup_" + name))
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, C_GOLD);
                        ImGui.Text($"Sound Alerts: {name}");
                        ImGui.PopStyleColor();
                        ImGui.Separator();
                        ImGui.Spacing();

                        // Sound Enable/Mute Checkbox
                        bool soundEnabled = !soundMuted;
                        if (ImGui.Checkbox("Enable sound alert for this target", ref soundEnabled))
                        {
                            if (soundEnabled)
                                _plugin.MutedWatchList.Remove(name);
                            else
                                _plugin.MutedWatchList.Add(name);
                            _plugin.SaveConfig();
                        }

                        ImGui.Spacing();
                        ImGui.Separator();
                        ImGui.Spacing();

                        // Custom WAV path text field
                        ImGui.PushStyleColor(ImGuiCol.Text, C_DIM);
                        ImGui.Text("Custom WAV file (optional):");
                        ImGui.PopStyleColor();

                        string inputVal = customWav ?? "";
                        ImGui.SetNextItemWidth(180f);
                        if (ImGui.InputTextWithHint("##wavpath", "alert.wav or full path", ref inputVal, 260))
                        {
                            if (string.IsNullOrWhiteSpace(inputVal))
                                _plugin.CustomSoundMap.Remove(name);
                            else
                                _plugin.CustomSoundMap[name] = inputVal.Trim();
                            _plugin.SaveConfig();
                        }

                        ImGui.Spacing();
                        if (ImGui.Button("Test##soundpoptest", new Vector2(50, 20)))
                        {
                            string soundToPlay = string.IsNullOrWhiteSpace(inputVal) ? null : inputVal;
                            _plugin.PlaySoundFile(soundToPlay);
                        }
                        ImGui.SameLine();
                        if (ImGui.Button("Clear##soundpopclr", new Vector2(50, 20)))
                        {
                            _plugin.MutedWatchList.Remove(name);
                            _plugin.CustomSoundMap.Remove(name);
                            _plugin.SaveConfig();
                            ImGui.CloseCurrentPopup();
                        }
                        ImGui.SameLine();
                        if (ImGui.Button("Close##soundpopclose", new Vector2(50, 20)))
                        {
                            ImGui.CloseCurrentPopup();
                        }

                        ImGui.EndPopup();
                    }
                    ImGui.PopID();

                    // Column 5: Delete
                    ImGui.TableNextColumn();
                    ImGui.PushID(name);
                    if (delPtr != IntPtr.Zero)
                    {
                        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(2, 2));
                        if (ImGui.ImageButton("##delwatch", delPtr, new Vector2(12, 12)))
                            toRemove = name;
                        ImGui.PopStyleVar();
                    }
                    else
                    {
                        if (ImGui.SmallButton("X##delwatch"))
                            toRemove = name;
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Remove from watch list");
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }

            if (toRemove != null) _plugin.RemoveFromWatchList(toRemove);

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            // ── Add Entry Inputs ───────────────────────────────────────────────
            float inputW = ImGui.GetContentRegionAvail().X - 170f;
            if (inputW < 80f) inputW = 80f;
            ImGui.SetNextItemWidth(inputW);
            ImGui.InputTextWithHint("##newentry", "Names are case-sensitive", ref _newWatchEntry, 64);
            ImGui.SameLine();
            if (ImGui.Button("Add##addw", new Vector2(45, 22)) && !string.IsNullOrWhiteSpace(_newWatchEntry))
            {
                _plugin.AddToWatchList(_newWatchEntry.Trim());
                _newWatchEntry = "";
            }
            ImGui.SameLine();
            if (ImGui.Button("+ Add Selected##addtgt", new Vector2(110, 22)))
            {
                int selId = Decal.Adapter.CoreManager.Current.Actions.CurrentSelection;
                if (selId != 0)
                {
                    var wo = Decal.Adapter.CoreManager.Current.WorldFilter[selId];
                    if (wo != null) _plugin.AddToWatchList(wo.Name);
                }
                else PluginCore.Chat("[ProximityAlert] No target selected.");
            }

            ImGui.Spacing();
            float availW = ImGui.GetContentRegionAvail().X;
            if (ImGui.Button("Load Pre-Built List##restoredefaults", new Vector2(availW * 0.5f - 4f, 22)))
            {
                ImGui.OpenPopup("Confirm Overwrite Mobs");
            }
            ImGui.SameLine(0, 8);
            if (ImGui.Button("Show Regex Syntax Help##regexhelp", new Vector2(availW * 0.5f - 4f, 22)))
            {
                PluginCore.PrintRegexHelp();
            }

            // ── Modal popup confirmation for overwriting custom watches ───────────────────────────
            var displaySize = ImGui.GetIO().DisplaySize;
            ImGui.SetNextWindowPos(new Vector2(displaySize.X * 0.5f, displaySize.Y * 0.5f), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));

            bool confirmPopupOpen = true;
            if (ImGui.BeginPopupModal("Confirm Overwrite Mobs", ref confirmPopupOpen, ImGuiWindowFlags.AlwaysAutoResize))
            {
                ImGui.Spacing();
                ImGui.PushStyleColor(ImGuiCol.Text, C_RED);
                ImGui.Text("⚠️ WARNING: CLEAR & OVERWRITE WATCHLIST");
                ImGui.PopStyleColor();
                ImGui.Spacing();

                ImGui.Text("Loading the pre-built list will completely CLEAR and OVERWRITE:");
                ImGui.BulletText("All of your custom watchlist targets");
                ImGui.BulletText("All custom sound mappings configured for targets");
                ImGui.Spacing();

                ImGui.PushStyleColor(ImGuiCol.Text, C_GOLD);
                ImGui.Text("This action cannot be undone. Are you sure you want to proceed?");
                ImGui.PopStyleColor();
                ImGui.Spacing();
                ImGui.Separator();
                ImGui.Spacing();

                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.5f, 0.1f, 0.1f, 1f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.7f, 0.15f, 0.15f, 1f));
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.9f, 0.2f, 0.2f, 1f));
                if (ImGui.Button("Yes, Overwrite##confirm_yes", new Vector2(120, 24)))
                {
                    _plugin.RestoreDefaultWatches();
                    ImGui.CloseCurrentPopup();
                }
                ImGui.PopStyleColor(3);

                ImGui.SameLine(0, 12);

                if (ImGui.Button("Cancel##confirm_no", new Vector2(120, 24)))
                {
                    ImGui.CloseCurrentPopup();
                }

                ImGui.EndPopup();
            }
        }

        private void RenderGeneralTab()
        {
            ImGui.Spacing();
            // ── Actions ────────────────────────────────────────────────────────
            ImGui.PushStyleColor(ImGuiCol.Text, C_GOLD);
            ImGui.Text("Main Commands");
            ImGui.PopStyleColor();
            ImGui.Separator();
            ImGui.Spacing();

            if (ImGui.Button("Sort##sort",         new Vector2(45, 22)))  _plugin.SortByDist();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Re-sorts all visible nearby entities instantly by distance.");
            ImGui.SameLine();
            if (ImGui.Button("Rescan##rescan",     new Vector2(55, 22)))  _plugin.DoScan();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Performs a fresh landscape scan for nearby objects.");
            ImGui.SameLine();
            if (ImGui.Button("Clear##clr",         new Vector2(45, 22)))  _plugin.ClearNearby();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Clears the scanner list until the next rescan or object spawn.");
            ImGui.SameLine();
            if (ImGui.Button("Reload##reload",     new Vector2(55, 22)))
            {
                _plugin.ReloadConfig();
                PluginCore.Chat("[ProximityAlert] Config reloaded from disk.");
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Reloads all watchlist patterns and settings from config.txt on disk.");

            ImGui.Spacing();
            ImGui.Separator();

            // ── Watch Alerts ───────────────────────────────────────────────────
            ImGui.PushStyleColor(ImGuiCol.Text, C_GOLD);
            ImGui.Text("Watch Alerts");
            ImGui.PopStyleColor();
            ImGui.Separator();
            ImGui.Spacing();

            // Chat Toggle
            bool alertChat = _plugin.AlertChat;
            if (alertChat) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.06f, 0.17f, 0.06f, 1f));
            if (ImGui.Button(alertChat ? "Chat: ON##ac" : "Chat: OFF##ac", new Vector2(75, 22)))
            {
                _plugin.AlertChat = !_plugin.AlertChat;
                _plugin.SaveConfig();
            }
            if (alertChat) ImGui.PopStyleColor();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Prints a message in local system chat when a watched mob/item enters proximity.");

            ImGui.SameLine();

            // Sound Toggle
            bool alertSound = _plugin.AlertSound;
            if (alertSound) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.06f, 0.17f, 0.06f, 1f));
            if (ImGui.Button(alertSound ? "Sound: ON##as" : "Sound: OFF##as", new Vector2(85, 22)))
            {
                _plugin.AlertSound = !_plugin.AlertSound;
                _plugin.SaveConfig();
            }
            if (alertSound) ImGui.PopStyleColor();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Plays a sound effect when a watched mob/item enters proximity.");



            ImGui.Spacing();
            ImGui.Separator();

            // ── Diagnostics ────────────────────────────────────────────────────
            ImGui.PushStyleColor(ImGuiCol.Text, C_GOLD);
            ImGui.Text("Diagnostics / Debug");
            ImGui.PopStyleColor();
            ImGui.Separator();
            ImGui.Spacing();

            ImGui.PushStyleColor(ImGuiCol.Text, C_DIM);
            ImGui.Text($"Tracked: {_plugin.Nearby.Count}  |  Watch entries: {_plugin.WatchList.Count}");
            ImGui.Text($"Selected ID: {(_plugin.SelectedId == 0 ? "none" : _plugin.SelectedId.ToString("X8"))}");
            ImGui.PopStyleColor();
        }


        private static readonly (string Name, uint Color)[] ColorPresets =
        {
            ("Grn", 0xFF00FF00),
            ("Wht", 0xFFFFFFFF),
            ("Red", 0xFFFF0000),
            ("Blu", 0xFF0000FF),
            ("Yel", 0xFFFFFF00),
            ("Org", 0xFFFF8000),
            ("Cyn", 0xFF00FFFF),
            ("Pur", 0xFF8000FF),
        };

        // ── Arrow shape picker ────────────────────────────────────────────────
        private static readonly (string Label, DecalD3DShape Shape)[] Shapes =
        {
            ("V.Arrow",  DecalD3DShape.VerticalArrow),
            ("H.Arrow",  DecalD3DShape.HorizontalArrow),
            ("Ring",     DecalD3DShape.Ring),
            ("Sphere",   DecalD3DShape.Sphere),
            ("Cylinder", DecalD3DShape.Cylinder),
        };

        private void RenderShapePicker()
        {
            for (int i = 0; i < Shapes.Length; i++)
            {
                if (i != 0) ImGui.SameLine(0, 2);
                var (label, shape) = Shapes[i];
                bool active = (_plugin.ArrowShape == shape);
                if (active) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.12f, 0.30f, 0.12f, 1f));
                if (ImGui.Button($"{label}##sh{i}", new Vector2(55, 20)))
                {
                    _plugin.ArrowShape = shape;
                    _plugin.SaveConfig();
                }
                if (active) ImGui.PopStyleColor();
            }
        }

        // ── Slider with -/+ step buttons ──────────────────────────────────────
        // Layout: [====slider====] [-] [+]  Label
        private static bool SliderWithButtons(string id, string label, ref float val, float min, float max, float step, string fmt)
        {
            bool changed = false;
            ImGui.SetNextItemWidth(130);
            changed |= ImGui.SliderFloat($"##{id}sl", ref val, min, max, fmt);
            ImGui.SameLine(0, 4);
            if (ImGui.Button($"-##{id}m", new Vector2(20, 18))) { val = (float)Math.Round(Math.Max(min, val - step), 2); changed = true; }
            ImGui.SameLine(0, 2);
            if (ImGui.Button($"+##{id}p", new Vector2(20, 18))) { val = (float)Math.Round(Math.Min(max, val + step), 2); changed = true; }
            ImGui.SameLine(0, 6);
            ImGui.Text(label);
            return changed;
        }

        private void RenderColorPresets(string tag, ref uint current)
        {
            for (int i = 0; i < ColorPresets.Length; i++)
            {
                if (i != 0) ImGui.SameLine();
                var (name, color) = ColorPresets[i];
                bool active = (current == color);
                var vc = ArgbToVec(color);
                ImGui.PushStyleColor(ImGuiCol.Text, vc);
                if (active) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.25f, 0.25f, 0.25f, 1f));
                if (ImGui.Button($"{(active ? "*" : "")}{name}##{tag}{i}", new Vector2(30, 20)))
                    current = color;
                if (active) ImGui.PopStyleColor();
                ImGui.PopStyleColor();
            }
        }

        private static Vector4 ArgbToVec(uint argb) => new Vector4(
            ((argb >> 16) & 0xFF) / 255f,
            ((argb >> 8)  & 0xFF) / 255f,
            (argb & 0xFF)         / 255f,
            ((argb >> 24) & 0xFF) / 255f);

        private static uint VecToArgb(Vector4 v) =>
            ((uint)(v.W * 255f) << 24) |
            ((uint)(v.X * 255f) << 16) |
            ((uint)(v.Y * 255f) << 8)  |
            ((uint)(v.Z * 255f));

        private static Vector4 GetClassColor(string className)
        {
            switch (className)
            {
                case "Monster":   return new Vector4(0.82f, 0.22f, 0.22f, 1f); // Crimson/Red
                case "Npc":       return new Vector4(0.22f, 0.57f, 0.84f, 1f); // Cyan/Blue
                case "Portal":    return new Vector4(0.67f, 0.31f, 0.90f, 1f); // Mystical Purple
                case "Vendor":    return new Vector4(0.84f, 0.69f, 0.16f, 1f); // Amber/Gold
                case "Container": return new Vector4(0.70f, 0.48f, 0.26f, 1f); // Warm Brown
                case "Corpse":    return new Vector4(0.57f, 0.57f, 0.57f, 1f); // Slate Gray
                case "Player":    return new Vector4(0.18f, 0.80f, 0.44f, 1f); // Emerald Green
                case "Lifestone": return new Vector4(0.20f, 0.60f, 0.86f, 1f); // Sky Blue
                case "Door":      return new Vector4(0.60f, 0.40f, 0.20f, 1f); // Wood Brown
                case "CombatPet": return new Vector4(0.61f, 0.35f, 0.71f, 1f); // Soft Amethyst
                default:          return new Vector4(0.85f, 0.85f, 0.85f, 1f); // Default Dim White
            }
        }

        private bool ColorPicker(string label, ref uint color)
        {
            var v = ArgbToVec(color);
            ImGui.SetNextItemWidth(150);
            if (!ImGui.ColorEdit4(label, ref v)) return false;
            color = VecToArgb(v);
            return true;
        }

        public void ResetPosition()
        {
            _savedPos = new Vector2(300, 300);
            _savedSize = new Vector2(200, 300);
            _firstRender = true;
        }

        public void ApplyConfigSettings()
        {
            _savedPos = new Vector2(_plugin.HudX, _plugin.HudY);
            _savedSize = new Vector2(_plugin.HudWidth, _plugin.HudHeight);
            _firstRender = true;
        }

        public void Dispose()
        {
            try
            {
                if (_hud != null)
                {
                    _hud.OnRender -= OnRender;
                    _hud.Dispose();
                }
                _textures?.Dispose();
            }
            catch { }
        }
    }
}