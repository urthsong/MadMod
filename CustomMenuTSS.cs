using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using MadMod;
using Sandbox.Game.GameSystems.TextSurfaceScripts;
using Sandbox.ModAPI;
using VRage.Game.GUI.TextPanel;
using VRage.Game.ModAPI;
using VRage.Utils;
using VRageMath;

[MyTextSurfaceScript("MadMod_CustomMenu", "MAD Menu")]
public class CustomMenuTSS : MyTSSCommon
{
    public override ScriptUpdate NeedsUpdate => ScriptUpdate.Update10;
    private readonly Queue<string> _messageLog = new Queue<string>();
    private const int MaxLines = 12;
    private readonly IMyTerminalBlock _block;
    private readonly IMyCubeGrid _grid;
    private readonly int _surfaceIndex = 0;
    private RectangleF _viewport;
    private MenuItem _rootMenu;
    private bool _isDirty = true;
    private int _ticksSinceLastRefresh = 0;
    private int _scrollOffset = 0;
    private readonly MenuNavigationState _navState = new MenuNavigationState();
    private readonly StringBuilder _measureSb = new StringBuilder(128);

    public CustomMenuTSS(IMyTextSurface surface, IMyCubeBlock block, Vector2 size)
    : base(surface, block, size)
    {
        _block = block as IMyTerminalBlock;
        _grid = block?.CubeGrid;

        var provider = block as IMyTextSurfaceProvider;
        if (provider != null)
        {
            for (int i = 0; i < provider.SurfaceCount; i++)
            {
                if (provider.GetSurface(i) == surface)
                {
                    _surfaceIndex = i;
                    break;
                }
            }
        }

        UpdateViewport();

        MenuCommandBus.OnCommandReceived += HandleMenuCommand;
        GridCommsNetworkManager.OnClientPacketDelivered += OnPacketReceived;
        DroneFleetController.OnFleetStateUpdated += OnFleetUpdated;
        LidarNavSession.OnNavStateUpdated += OnFleetUpdated;

        if (_block != null)
        {
            _block.CustomDataChanged += OnBlockCustomDataChanged;
        }

        if (_grid != null)
        {
            _grid.OnBlockAdded += OnGridChanged;
            _grid.OnBlockRemoved += OnGridChanged;
        }

        _rootMenu = MenuDefinition.BuildMenuTreeForGrid(_grid, _block, _surfaceIndex);
    }

    private void UpdateViewport()
    {
        _viewport = new RectangleF(
            (m_surface.TextureSize - m_surface.SurfaceSize) / 2f,
            m_surface.SurfaceSize
        );
    }

    private void OnBlockCustomDataChanged(IMyTerminalBlock obj)
    {
        _isDirty = true;
    }

    private void OnFleetUpdated()
    {
        _isDirty = true;
    }

    private void OnPacketReceived(CommsNetPacket packet)
    {
        if (m_block == null || m_block.Closed || m_block.CubeGrid.EntityId != packet.TargetGridId)
            return;

        string formattedLine = $"[{packet.Channel}] {packet.StringPayload}";

        if (_messageLog.Count >= MaxLines)
            _messageLog.Dequeue();

        _messageLog.Enqueue(formattedLine);
        _isDirty = true;
    }

    private void OnGridChanged(IMySlimBlock slimBlock)
    {
        if (slimBlock?.FatBlock is IMyTerminalBlock)
        {
            _isDirty = true;
        }
    }

    public override void Dispose()
    {
        MenuCommandBus.OnCommandReceived -= HandleMenuCommand;
        GridCommsNetworkManager.OnClientPacketDelivered -= OnPacketReceived;
        DroneFleetController.OnFleetStateUpdated -= OnFleetUpdated;
        LidarNavSession.OnNavStateUpdated -= OnFleetUpdated;

        if (_block != null)
        {
            _block.CustomDataChanged -= OnBlockCustomDataChanged;
        }

        if (_grid != null)
        {
            _grid.OnBlockAdded -= OnGridChanged;
            _grid.OnBlockRemoved -= OnGridChanged;
        }
        base.Dispose();
    }

    public override void Run()
    {
        try
        {
            base.Run();
            UpdateViewport();

            // Refresh every ~3 seconds (18 ticks at Update10) to catch block renames
            _ticksSinceLastRefresh++;
            if (_ticksSinceLastRefresh >= 18)
            {
                _isDirty = true;
                _ticksSinceLastRefresh = 0;
            }

            if (_isDirty)
            {
                RefreshMenu();
                _isDirty = false;
            }
            DrawMenu();
        }
        catch (Exception ex)
        {
            DrawError(ex);
        }
    }

    private void DrawError(Exception ex)
    {
        MyLog.Default.WriteLine($"[MadMod] Exception in CustomMenuTSS.Run: {ex}");
        using (var frame = m_surface.DrawFrame())
        {
            frame.Add(new MySprite()
            {
                Type = SpriteType.TEXT,
                Data = $"MAD Menu Error: {ex.Message}",
                Position = _viewport.Position + new Vector2(8f, 8f),
                RotationOrScale = 0.6f,
                Color = Color.Red,
                Alignment = TextAlignment.LEFT,
                FontId = "White"
            });
        }
    }

    private void RefreshMenu()
    {
        _rootMenu = MenuDefinition.BuildMenuTreeForGrid(_grid, _block, _surfaceIndex);
    }

    private void GetDisplaySettings(out float fontScale, out Color fontColor, out Color bgColor)
    {
        fontScale = -1f;
        fontColor = Color.White;
        bgColor = Color.Transparent;

        if (_block != null && !string.IsNullOrWhiteSpace(_block.CustomData))
        {
            string scaleKey = $"MadModFontScale_{_surfaceIndex}=";
            string fgKey = $"MadModFontColor_{_surfaceIndex}=";
            string bgKey = $"MadModBgColor_{_surfaceIndex}=";

            string[] lines = _block.CustomData.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.StartsWith(scaleKey, StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("MadModFontScale=", StringComparison.OrdinalIgnoreCase))
                {
                    int eq = line.IndexOf('=');
                    float val;
                    if (eq > 0 && float.TryParse(line.Substring(eq + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                        fontScale = MathHelper.Clamp(val, 0.40f, 1.50f);
                }
                else if (line.StartsWith(fgKey, StringComparison.OrdinalIgnoreCase) ||
                         line.StartsWith("MadModFontColor=", StringComparison.OrdinalIgnoreCase))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0)
                        fontColor = MenuDefinition.ParseThemeColor(line.Substring(eq + 1).Trim(), Color.White);
                }
                else if (line.StartsWith(bgKey, StringComparison.OrdinalIgnoreCase) ||
                         line.StartsWith("MadModBgColor=", StringComparison.OrdinalIgnoreCase))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0)
                        bgColor = MenuDefinition.ParseThemeColor(line.Substring(eq + 1).Trim(), Color.Transparent);
                }
            }
        }

        if (fontScale <= 0f)
        {
            float minDim = Math.Min(_viewport.Width, _viewport.Height);
            if (_viewport.Width < 200f || minDim < 150f) fontScale = 0.50f;
            else if (_viewport.Width < 300f || minDim < 220f) fontScale = 0.62f;
            else if (_viewport.Width < 420f || minDim < 320f) fontScale = 0.75f;
            else fontScale = 0.90f;
        }
    }

    private float MeasureTextWidth(string text, string fontId, float scale)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        _measureSb.Clear();
        _measureSb.Append(text);
        return m_surface.MeasureStringInPixels(_measureSb, fontId, scale).X;
    }

    private float MeasureLineHeight(string fontId, float scale)
    {
        _measureSb.Clear();
        _measureSb.Append("Mg");
        return m_surface.MeasureStringInPixels(_measureSb, fontId, scale).Y;
    }

    private string FitTextToWidth(string text, string fontId, float scale, float maxWidthPx)
    {
        if (string.IsNullOrEmpty(text) || maxWidthPx <= 4f)
            return string.Empty;

        if (MeasureTextWidth(text, fontId, scale) <= maxWidthPx)
            return text;

        int len = text.Length;
        while (len > 2)
        {
            len--;
            _measureSb.Clear();
            _measureSb.Append(text, 0, len).Append("..");
            if (m_surface.MeasureStringInPixels(_measureSb, fontId, scale).X <= maxWidthPx)
                return _measureSb.ToString();
        }
        return "..";
    }

    private void DrawMenu()
    {
        if (_rootMenu == null) return;

        string currentTitle;
        List<MenuItem> currentItems = _navState.GetCurrentItems(_rootMenu, out currentTitle);

        const string fontId = "White";
        float baseScale;
        Color fontColor;
        Color bgColor;
        GetDisplaySettings(out baseScale, out fontColor, out bgColor);

        Color dimFontColor = new Color(
            (byte)(fontColor.R * 0.62f),
            (byte)(fontColor.G * 0.62f),
            (byte)(fontColor.B * 0.62f),
            (byte)255
        );

        float scaleRatio = baseScale / 0.90f;

        float padding = MathHelper.Clamp(14f * scaleRatio, 5f, 16f);
        float textLineH = MeasureLineHeight(fontId, baseScale);
        float headerHeight = textLineH + (8f * scaleRatio);
        float rowHeight = textLineH + MathHelper.Clamp(8f * scaleRatio, 3f, 10f);

        float telemetryScale = Math.Max(0.42f, baseScale * 0.76f);
        float telemetryLineH = MeasureLineHeight(fontId, telemetryScale);
        float telemetryBarHeight = telemetryLineH + MathHelper.Clamp(6f * scaleRatio, 2f, 6f);

        float innerWidth = Math.Max(20f, _viewport.Width - (padding * 2f));
        using (var frame = m_surface.DrawFrame())
        {
            // 0. Optional custom viewport background
            if (bgColor.A > 0)
            {
                frame.Add(new MySprite()
                {
                    Type = SpriteType.TEXTURE,
                    Data = "SquareSimple",
                    Position = _viewport.Position + new Vector2(0f, _viewport.Height / 2f),
                    Size = new Vector2(_viewport.Width, _viewport.Height),
                    Color = bgColor,
                    Alignment = TextAlignment.LEFT
                });
            }
            // 1. Header Bar
            string fittedTitle = FitTextToWidth(currentTitle, fontId, baseScale, innerWidth);
            frame.Add(new MySprite()
            {
                Type = SpriteType.TEXT,
                Data = fittedTitle,
                Position = _viewport.Position + new Vector2(padding, padding * 0.4f),
                RotationOrScale = baseScale,
                Color = new Color(0, 180, 255),
                Alignment = TextAlignment.LEFT,
                FontId = fontId
            });
            // Header divider line
            float dividerY = _viewport.Position.Y + (padding * 0.4f) + headerHeight - 2f;
            frame.Add(new MySprite()
            {
                Type = SpriteType.TEXTURE,
                Data = "SquareSimple",
                Position = new Vector2(_viewport.Position.X + padding, dividerY),
                Size = new Vector2(innerWidth, Math.Max(1f, 2f * scaleRatio)),
                Color = new Color(0, 180, 255, 120),
                Alignment = TextAlignment.LEFT
            });
            // Fleet telemetry strip
            int totalDrones = 0, activeCount = 0, combatCount = 0;
            float minPwr = 100f, minHull = 100f;
            if (_grid != null)
            {
                DroneFleetController.Instance?.GetFleetSummaryForLeader(_grid.EntityId, out totalDrones, out activeCount, out combatCount, out minPwr, out minHull);
            }
            string rawSummary = totalDrones > 0
            ? (_viewport.Width < 260f
            ? $"FLT:{activeCount}/{totalDrones} CMB:{combatCount} P:{minPwr:F0}% H:{minHull:F0}%"
            : $"FLEET: {activeCount}/{totalDrones} ACT | CMBT:{combatCount} | PWR:{minPwr:F0}% | HULL:{minHull:F0}%")
            : (_viewport.Width < 260f ? "FLT: NONE" : "FLEET: NO ASSIGNED DRONES");
            string fittedSummary = FitTextToWidth(rawSummary, fontId, telemetryScale, innerWidth);
            Color summaryColor = combatCount > 0 ? new Color(255, 90, 90)
            : (minPwr < 25f || minHull < 75f) ? new Color(255, 190, 60)
            : new Color(120, 220, 180);
            float telemetryY = dividerY + 2f;
            frame.Add(new MySprite()
            {
                Type = SpriteType.TEXT,
                Data = fittedSummary,
                Position = new Vector2(_viewport.Position.X + padding, telemetryY),
                RotationOrScale = telemetryScale,
                Color = summaryColor,
                Alignment = TextAlignment.LEFT,
                FontId = fontId
            });
            if (currentItems.Count == 0) return;
            // 2. Calculate visible row budget
            float listTopY = telemetryY + telemetryBarHeight;
            float availableHeight = (_viewport.Position.Y + _viewport.Height - (padding * 0.4f)) - listTopY;
            int maxVisibleRows = Math.Max(1, (int)(availableHeight / rowHeight));
            // 3. Keep SelectedIndex within visible scroll window
            if (_navState.SelectedIndex < _scrollOffset)
            {
                _scrollOffset = _navState.SelectedIndex;
            }
            else if (_navState.SelectedIndex >= _scrollOffset + maxVisibleRows)
            {
                _scrollOffset = _navState.SelectedIndex - maxVisibleRows + 1;
            }
            int maxOffset = Math.Max(0, currentItems.Count - maxVisibleRows);
            _scrollOffset = MathHelper.Clamp(_scrollOffset, 0, maxOffset);
            bool needsScrollbar = currentItems.Count > maxVisibleRows;
            float scrollbarWidth = needsScrollbar ? MathHelper.Clamp(7f * scaleRatio, 4f, 8f) : 0f;
            float rowWidth = innerWidth - (needsScrollbar ? scrollbarWidth + (4f * scaleRatio) : 0f);
            float textInset = MathHelper.Clamp(8f * scaleRatio, 3f, 10f);
            float badgeScale = Math.Max(0.42f, baseScale * 0.86f);
            // 4. Draw visible items with pixel-measured clipping
            int endIndex = Math.Min(currentItems.Count, _scrollOffset + maxVisibleRows);
            for (int i = _scrollOffset; i < endIndex; i++)
            {
                int visibleSlot = i - _scrollOffset;
                bool isSelected = (i == _navState.SelectedIndex);
                Vector2 rowPos = new Vector2(_viewport.Position.X + padding, listTopY + (visibleSlot * rowHeight));
                if (isSelected)
                {
                    frame.Add(new MySprite()
                    {
                        Type = SpriteType.TEXTURE,
                        Data = "SquareSimple",
                        Position = rowPos + new Vector2(0f, rowHeight / 2f),
                        Size = new Vector2(rowWidth, Math.Max(4f, rowHeight - 2f)),
                        Color = new Color(0, 150, 255, 100),
                        Alignment = TextAlignment.LEFT
                    });
                }
                string fullLabel = currentItems[i].Label;
                string mainText = fullLabel;
                string badgeText = null;
                int bracketIdx = fullLabel.LastIndexOf('[');
                if (bracketIdx > 0 && fullLabel.EndsWith("]"))
                {
                    mainText = fullLabel.Substring(0, bracketIdx).TrimEnd();
                    badgeText = fullLabel.Substring(bracketIdx);
                }
                float badgeReservedWidth = 0f;
                if (!string.IsNullOrEmpty(badgeText))
                {
                    float maxBadgeWidth = rowWidth * 0.45f;
                    badgeText = FitTextToWidth(badgeText, fontId, badgeScale, maxBadgeWidth);
                    badgeReservedWidth = MeasureTextWidth(badgeText, fontId, badgeScale) + (6f * scaleRatio);
                }
                float maxMainWidth = Math.Max(12f, rowWidth - (textInset * 2f) - badgeReservedWidth);
                string fittedMain = FitTextToWidth(mainText, fontId, baseScale, maxMainWidth);
                float textVerticalOffset = Math.Max(1f, (rowHeight - textLineH) * 0.5f);
                frame.Add(new MySprite()
                {
                    Type = SpriteType.TEXT,
                    Data = fittedMain,
                    Position = rowPos + new Vector2(textInset, textVerticalOffset),
                    RotationOrScale = baseScale,
                    Color = isSelected ? fontColor : dimFontColor,
                    Alignment = TextAlignment.LEFT,
                    FontId = fontId
                });
                if (!string.IsNullOrEmpty(badgeText))
                {
                    Color badgeColor = GetBadgeColor(badgeText);
                    float badgeLineH = MeasureLineHeight(fontId, badgeScale);
                    float badgeVerticalOffset = Math.Max(1f, (rowHeight - badgeLineH) * 0.5f);
                    frame.Add(new MySprite()
                    {
                        Type = SpriteType.TEXT,
                        Data = badgeText,
                        Position = rowPos + new Vector2(rowWidth - textInset, badgeVerticalOffset),
                        RotationOrScale = badgeScale,
                        Color = badgeColor,
                        Alignment = TextAlignment.RIGHT,
                        FontId = fontId
                    });
                }
            }
            // 5. Proportional scrollbar
            if (needsScrollbar)
            {
                float trackHeight = maxVisibleRows * rowHeight;
                float trackX = _viewport.Position.X + _viewport.Width - padding - scrollbarWidth;
                frame.Add(new MySprite()
                {
                    Type = SpriteType.TEXTURE,
                    Data = "SquareSimple",
                    Position = new Vector2(trackX, listTopY + trackHeight / 2f),
                    Size = new Vector2(scrollbarWidth, trackHeight),
                    Color = new Color(255, 255, 255, 30),
                    Alignment = TextAlignment.LEFT
                });
                float thumbRatio = (float)maxVisibleRows / currentItems.Count;
                float thumbHeight = Math.Max(8f, trackHeight * thumbRatio);
                float scrollProgress = (float)_scrollOffset / maxOffset;
                float thumbTopY = listTopY + scrollProgress * (trackHeight - thumbHeight);
                frame.Add(new MySprite()
                {
                    Type = SpriteType.TEXTURE,
                    Data = "SquareSimple",
                    Position = new Vector2(trackX, thumbTopY + thumbHeight / 2f),
                    Size = new Vector2(scrollbarWidth, thumbHeight),
                    Color = new Color(0, 180, 255, 200),
                    Alignment = TextAlignment.LEFT
                });
            }
        }
    }
    private Color GetBadgeColor(string badge)
    {
        if (badge.Contains("COAST")) return new Color(80, 255, 160);      // Mint Green (zero-thrust drift)
        if (badge.Contains("FOLLOW")) return new Color(0, 210, 255);      // Bright Cyan (active formation)
        if (badge.Contains("PATROL")) return new Color(255, 185, 50);     // Amber
        if (badge.Contains("HOME")) return new Color(255, 230, 90);       // Gold
        if (badge.Contains("LINKED")) return new Color(130, 190, 255);    // Soft Blue
        if (badge.Contains("LEAD")) return new Color(200, 130, 255);      // Violet (sub-leader node)
        if (badge.Contains("OTHER-LDR")) return new Color(130, 130, 130); // Dim Gray (assigned elsewhere)
        if (badge.Contains("NO-COMM")) return new Color(255, 140, 80);    // Orange (antenna offline)
        if (badge.Contains("COMBAT")) return new Color(255, 80, 80);      // Red (combat override)
        return Color.LightGray;
    }
    private void HandleMenuCommand(long blockEntityId, MenuCommand command)
    {
        if (_block == null || _block.EntityId != blockEntityId || _rootMenu == null) return;
        _navState.ApplyCommand(command, _rootMenu, executeBlockAction: false);
    }
}