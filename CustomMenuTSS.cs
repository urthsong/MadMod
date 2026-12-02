using System;
using System.Collections.Generic;
using MadMod;
using Sandbox.Game.GameSystems.TextSurfaceScripts;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.GUI.TextPanel;
using VRage.Game.ModAPI;
using VRage.ModAPI;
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
    private RectangleF _viewport;
    private MenuItem _rootMenu;
    private bool _isDirty = true;
    private int _ticksSinceLastRefresh = 0;
    private int _scrollOffset = 0;
    private readonly MenuNavigationState _navState = new MenuNavigationState();

    public CustomMenuTSS(IMyTextSurface surface, IMyCubeBlock block, Vector2 size)
    : base(surface, block, size)
    {
        _block = block as IMyTerminalBlock;
        _grid = block?.CubeGrid;

        // Calculate the visible viewport from m_surface
        _viewport = new RectangleF(
            (m_surface.TextureSize - m_surface.SurfaceSize) / 2f,
            m_surface.SurfaceSize
        );


        MenuCommandBus.OnCommandReceived += HandleMenuCommand;
        GridCommsNetworkManager.OnClientPacketDelivered += OnPacketReceived;
        DroneFleetController.OnFleetStateUpdated += OnFleetUpdated;

        if (_grid != null)
        {
            _grid.OnBlockAdded += OnGridChanged;
            _grid.OnBlockRemoved += OnGridChanged;
        }

        // Populates the root menu tree
        _rootMenu = MenuDefinition.BuildMenuTreeForGrid(_grid);
    }

    private void OnFleetUpdated()
    {
        _isDirty = true;
    }

    private void OnPacketReceived(CommsNetPacket packet)
    {
        // Ensure this TSS belongs to a block on the grid that received the transmission
        if (m_block == null || m_block.Closed || m_block.CubeGrid.EntityId != packet.TargetGridId)
            return;

        // TODO
        // Optional: Filter by channel (e.g., stored in block CustomData or terminal property)
        // if (packet.Channel != _subscribedChannel) return;

        string formattedLine = $"[{packet.Channel}] {packet.StringPayload}";

        if (_messageLog.Count >= MaxLines)
            _messageLog.Dequeue();

        _messageLog.Enqueue(formattedLine);
        //TODO the new lines need to be added as menu items to the network section for drones
        _isDirty = true;
    }


    private void OnGridChanged(IMySlimBlock slimBlock)
    {
        // Only mark dirty if the added/removed block is a terminal block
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
                Position = _viewport.Position + new Vector2(16f, 16f),
                RotationOrScale = 0.8f,
                Color = Color.Red,
                Alignment = TextAlignment.LEFT,
                FontId = "White"
            });
        }
    }

    private void RefreshMenu()
    {
        _rootMenu = MenuDefinition.BuildMenuTreeForGrid(_grid);
    }

    private void DrawMenu()
    {
        if (_rootMenu == null) return;

        string currentTitle;
        List<MenuItem> currentItems = _navState.GetCurrentItems(_rootMenu, out currentTitle);

        using (var frame = m_surface.DrawFrame())
        {
            float padding = 16f;
            float headerHeight = 36f;
            float rowHeight = 36f;

            // 1. Draw the Header Bar (shows "MAIN MENU" or "DOORS >")
            frame.Add(new MySprite()
            {
                Type = SpriteType.TEXT,
                Data = currentTitle,
                Position = _viewport.Position + new Vector2(padding, padding * 0.5f),
                RotationOrScale = 0.9f,
                Color = new Color(0, 180, 255),
                Alignment = TextAlignment.LEFT,
                FontId = "White"
            });

            // Header divider line
            frame.Add(new MySprite()
            {
                Type = SpriteType.TEXTURE,
                Data = "SquareSimple",
                Position = _viewport.Position + new Vector2(padding, padding * 0.5f + headerHeight - 4f),
                Size = new Vector2(_viewport.Width - (padding * 2f), 2f),
                Color = new Color(0, 180, 255, 120),
                Alignment = TextAlignment.LEFT
            });
            float telemetryBarHeight = 26f;
            int totalDrones = 0, activeCount = 0, combatCount = 0;
            float minPwr = 100f, minHull = 100f;
            DroneFleetController.Instance?.GetFleetSummaryForLeader(_grid.EntityId, out totalDrones, out activeCount, out combatCount, out minPwr, out minHull);

            string summaryText = totalDrones > 0
                ? $"FLEET: {activeCount}/{totalDrones} ACT | CMBT:{combatCount} | PWR:{minPwr:F0}% | HULL:{minHull:F0}%"
                : "FLEET: NO ASSIGNED DRONES";

            Color summaryColor = combatCount > 0 ? new Color(255, 90, 90)
                               : (minPwr < 25f || minHull < 75f) ? new Color(255, 190, 60)
                               : new Color(120, 220, 180);

            float telemetryY = _viewport.Position.Y + padding * 0.5f + headerHeight + 2f;
            frame.Add(new MySprite()
            {
                Type = SpriteType.TEXT,
                Data = summaryText,
                Position = new Vector2(_viewport.Position.X + padding, telemetryY),
                RotationOrScale = 0.68f,
                Color = summaryColor,
                Alignment = TextAlignment.LEFT,
                FontId = "White"
            });

            if (currentItems.Count == 0) return;

            // 2. Calculate how many rows fit below the header
            //float listTopY = _viewport.Position.Y + padding * 0.5f + headerHeight + 4f;
            // Shift listTopY down to make room for the telemetry strip:
            float listTopY = telemetryY + telemetryBarHeight;
            float availableHeight = (_viewport.Position.Y + _viewport.Height - padding) - listTopY;
            int maxVisibleRows = Math.Max(1, (int)(availableHeight / rowHeight));

            // 3. Adjust _scrollOffset so SelectedIndex always stays inside the visible window
            if (_navState.SelectedIndex < _scrollOffset)
            {
                _scrollOffset = _navState.SelectedIndex;
            }
            else if (_navState.SelectedIndex >= _scrollOffset + maxVisibleRows)
            {
                _scrollOffset = _navState.SelectedIndex - maxVisibleRows + 1;
            }

            // Clamp _scrollOffset in case items were removed on grid refresh
            int maxOffset = Math.Max(0, currentItems.Count - maxVisibleRows);
            _scrollOffset = MathHelper.Clamp(_scrollOffset, 0, maxOffset);

            bool needsScrollbar = currentItems.Count > maxVisibleRows;
            float scrollbarWidth = needsScrollbar ? 8f : 0f;
            float rowWidth = _viewport.Width - (padding * 2f) - (needsScrollbar ? scrollbarWidth + 6f : 0f);

            // 4. Draw only the visible slice of items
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
                        Position = rowPos + new Vector2(0, rowHeight / 2f),
                        Size = new Vector2(rowWidth, rowHeight - 4f),
                        Color = new Color(0, 150, 255, 100),
                        Alignment = TextAlignment.LEFT
                    });
                }

                string fullLabel = currentItems[i].Label;
                string mainText = fullLabel;
                string badgeText = null;

                // Extract trailing "[...]" badge if present
                int bracketIdx = fullLabel.LastIndexOf('[');
                if (bracketIdx > 0 && fullLabel.EndsWith("]"))
                {
                    mainText = fullLabel.Substring(0, bracketIdx).TrimEnd();
                    badgeText = fullLabel.Substring(bracketIdx);
                }

                // Left-aligned ship/menu label
                frame.Add(new MySprite()
                {
                    Type = SpriteType.TEXT,
                    Data = mainText,
                    Position = rowPos + new Vector2(10, 4),
                    RotationOrScale = 0.9f,
                    Color = isSelected ? Color.White : Color.Gray,
                    Alignment = TextAlignment.LEFT,
                    FontId = "White"
                });

                // Right-aligned color-coded status badge
                if (!string.IsNullOrEmpty(badgeText))
                {
                    Color badgeColor = GetBadgeColor(badgeText);
                    frame.Add(new MySprite()
                    {
                        Type = SpriteType.TEXT,
                        Data = badgeText,
                        Position = rowPos + new Vector2(rowWidth - 10f, 6f),
                        RotationOrScale = 0.78f,
                        Color = badgeColor,
                        Alignment = TextAlignment.RIGHT,
                        FontId = "White"
                    });
                }
            }

            // 5. Draw a proportional scrollbar on the right if the list overflows
            if (needsScrollbar)
            {
                float trackHeight = maxVisibleRows * rowHeight;
                float trackX = _viewport.Position.X + _viewport.Width - padding - scrollbarWidth;

                // Background track
                frame.Add(new MySprite()
                {
                    Type = SpriteType.TEXTURE,
                    Data = "SquareSimple",
                    Position = new Vector2(trackX, listTopY + trackHeight / 2f),
                    Size = new Vector2(scrollbarWidth, trackHeight),
                    Color = new Color(255, 255, 255, 30),
                    Alignment = TextAlignment.LEFT
                });

                // Active thumb
                float thumbRatio = (float)maxVisibleRows / currentItems.Count;
                float thumbHeight = Math.Max(16f, trackHeight * thumbRatio);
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
        if (badge.Contains("COAST")) return new Color(80, 255, 160);  // Mint Green (zero-thrust drift)
        if (badge.Contains("FOLLOW")) return new Color(0, 210, 255);   // Bright Cyan (active formation)
        if (badge.Contains("PATROL")) return new Color(255, 185, 50);  // Amber
        if (badge.Contains("HOME")) return new Color(255, 230, 90);  // Gold
        if (badge.Contains("LINKED")) return new Color(130, 190, 255); // Soft Blue
        if (badge.Contains("LEAD")) return new Color(200, 130, 255); // Violet (sub-leader node)
        if (badge.Contains("OTHER-LDR")) return new Color(130, 130, 130); // Dim Gray (assigned elsewhere)
        if (badge.Contains("COMBAT")) return new Color(255, 80, 80); // Red (combat override)
        return Color.LightGray;
    }



    private void HandleMenuCommand(long blockEntityId, MenuCommand command)
    {
        if (_block == null || _block.EntityId != blockEntityId || _rootMenu == null) return;

        // executeBlockAction is false on client because the server already ran it
        _navState.ApplyCommand(command, _rootMenu, executeBlockAction: false);
    }


}