// SPDX-License-Identifier: GPL-3.0-or-later
namespace OpenPvz.Core;

public sealed class StageCell
{
    public int Row { get; }
    public int Col { get; }
    public TerrainKind Terrain { get; set; }
    public EntityId[] Slots { get; } = new EntityId[4];

    public StageCell(int row, int col, TerrainKind terrain = TerrainKind.Grass)
    {
        Row = row;
        Col = col;
        Terrain = terrain;
    }

    public EntityId GetOccupant(GridSlotLayer layer) => Slots[(int)layer];
    public void SetOccupant(GridSlotLayer layer, EntityId id) => Slots[(int)layer] = id;
}

/// <summary>
/// Continuous 2.5D stage coordinate space with an optional reference cell grid.
/// Classic 5x9 lawn is just one StageGrid configuration; physics &amp; projectiles never lock to discrete rows.
/// </summary>
public sealed class StageGrid
{
    public int Rows { get; }
    public int Cols { get; }
    public float WidthSlots { get; }
    public float HeightSlots { get; }

    private readonly StageCell[,] _cells;

    public StageGrid(int rows = 5, int cols = 9, TerrainKind defaultTerrain = TerrainKind.Grass)
    {
        Rows = Math.Max(1, rows);
        Cols = Math.Max(1, cols);
        WidthSlots = Cols;
        HeightSlots = Rows;
        _cells = new StageCell[Rows, Cols];
        for (int r = 0; r < Rows; r++)
        {
            for (int c = 0; c < Cols; c++)
            {
                _cells[r, c] = new StageCell(r, c, defaultTerrain);
            }
        }
    }

    public bool InGridBounds(int row, int col) => row >= 0 && row < Rows && col >= 0 && col < Cols;

    public StageCell GetCell(int row, int col) => _cells[row, col];

    public StageCell? TryGetCell(int row, int col) => InGridBounds(row, col) ? _cells[row, col] : null;

    public float ColCenterX(int col) => col + 0.5f;

    public float RowCenterY(int row) => row + 0.5f;

    public Vec3 CellCenter(int row, int col) => new(ColCenterX(col), RowCenterY(row), 0f);

    public (int Row, int Col) PosToCell(Vec3 pos) => ((int)MathF.Floor(pos.Y), (int)MathF.Floor(pos.X));

    public void ClearEntityFromCell(Entity entity)
    {
        if (!InGridBounds(entity.GridRow, entity.GridCol)) return;
        var cell = _cells[entity.GridRow, entity.GridCol];
        if (cell.GetOccupant(entity.SlotLayer) == entity.Id)
        {
            cell.SetOccupant(entity.SlotLayer, EntityId.None);
        }
    }
}
