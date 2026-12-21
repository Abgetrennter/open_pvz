// SPDX-License-Identifier: GPL-3.0-or-later
namespace OpenPvz.Core;

public sealed class GridCell
{
    public int Lane { get; }
    public int Col { get; }
    public TerrainKind Terrain { get; set; }
    public EntityId[] Slots { get; } = new EntityId[4]; // indexed by GridSlotLayer
    public List<BuffInstance> Buffs { get; } = new();

    public GridCell(int lane, int col, TerrainKind terrain = TerrainKind.Grass)
    {
        Lane = lane;
        Col = col;
        Terrain = terrain;
    }

    public EntityId GetOccupant(GridSlotLayer layer) => Slots[(int)layer];

    public void SetOccupant(GridSlotLayer layer, EntityId id) => Slots[(int)layer] = id;

    public void AddOrRefreshBuff(BuffInstance buff)
    {
        if (buff.StackPolicy == BuffStackPolicy.Refresh)
        {
            Buffs.RemoveAll(b => string.Equals(b.BuffId, buff.BuffId, StringComparison.Ordinal));
        }
        Buffs.Add(buff);
    }

    public void RemoveBuffsBySource(string sourceId)
    {
        Buffs.RemoveAll(b => string.Equals(b.SourceId, sourceId, StringComparison.Ordinal));
    }

    public void TickBuffs()
    {
        for (int i = Buffs.Count - 1; i >= 0; i--)
        {
            var b = Buffs[i];
            if (b.IsPermanent) continue;
            b.RemainingTicks--;
            if (b.RemainingTicks <= 0)
            {
                Buffs.RemoveAt(i);
            }
        }
    }
}

public sealed class LawnBoard
{
    public const float SlotWidthPixels = 80f;
    public const float LaneHeightPixels = 96f;

    public int Lanes { get; }
    public int Columns { get; }
    private readonly GridCell[,] _cells;

    public LawnBoard(int lanes = 5, int columns = 9, TerrainKind defaultTerrain = TerrainKind.Grass)
    {
        Lanes = Math.Max(1, lanes);
        Columns = Math.Max(1, columns);
        _cells = new GridCell[Lanes, Columns];
        for (int l = 0; l < Lanes; l++)
        {
            for (int c = 0; c < Columns; c++)
            {
                _cells[l, c] = new GridCell(l, c, defaultTerrain);
            }
        }
    }

    public bool InBounds(int lane, int col) => lane >= 0 && lane < Lanes && col >= 0 && col < Columns;

    public GridCell GetCell(int lane, int col) => _cells[lane, col];

    public GridCell? TryGetCell(int lane, int col) => InBounds(lane, col) ? _cells[lane, col] : null;

    public int XToCol(float x) => (int)MathF.Floor(x);

    public float ColCenterX(int col) => col + 0.5f;

    public void ClearEntityFromBoard(Entity entity)
    {
        if (!InBounds(entity.Lane, entity.Col)) return;
        var cell = _cells[entity.Lane, entity.Col];
        if (cell.GetOccupant(entity.SlotLayer) == entity.Id)
        {
            cell.SetOccupant(entity.SlotLayer, EntityId.None);
        }
        cell.RemoveBuffsBySource($"entity:{entity.Id.Value}");
    }
}
