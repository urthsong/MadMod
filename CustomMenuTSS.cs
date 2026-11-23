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

    private readonly IMyTerminalBlock _block;
    private readonly IMyCubeGrid _grid;
    private RectangleF _viewport;

    private MenuItem _rootMenu;

    private bool _isDirty = true;
    private int _ticksSinceLastRefresh = 0;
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

        if (_grid != null)
        {
            _grid.OnBlockAdded += OnGridChanged;
            _grid.OnBlockRemoved += OnGridChanged;
        }

        // Populates the root menu tree
        _rootMenu = MenuDefinition.BuildMenuTreeForGrid(_grid);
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
        if (_grid != null)
        {
            _grid.OnBlockAdded -= OnGridChanged;
            _grid.OnBlockRemoved -= OnGridChanged;
        }
        base.Dispose();
    }

    public override void Run()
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
            // Optional: Draw currentTitle at the top as a header
            Vector2 startPos = _viewport.Position + new Vector2(20, 20);
            float rowHeight = 40f;
            float rowWidth = _viewport.Width - 40f;

            for (int i = 0; i < currentItems.Count; i++)
            {
                bool isSelected = (i == _navState.SelectedIndex);
                Vector2 rowPos = startPos + new Vector2(0, i * rowHeight);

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

                frame.Add(new MySprite()
                {
                    Type = SpriteType.TEXT,
                    Data = currentItems[i].Label,
                    Position = rowPos + new Vector2(10, 4),
                    RotationOrScale = 1.0f,
                    Color = isSelected ? Color.White : Color.Gray,
                    Alignment = TextAlignment.LEFT,
                    FontId = "White"
                });
            }
        }
    }


    private void HandleMenuCommand(long blockEntityId, MenuCommand command)
    {
        if (_block == null || _block.EntityId != blockEntityId || _rootMenu == null) return;

        // executeBlockAction is false on client because the server already ran it
        _navState.ApplyCommand(command, _rootMenu, executeBlockAction: false);
    }


}