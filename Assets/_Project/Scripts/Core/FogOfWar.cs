using UnityEngine;

/// <summary>
/// Туман войны.
///
/// Каждая клетка карты находится в одном из трёх состояний:
///   1. Не разведана — тайл вообще не показывается (renderer выключен).
///   2. Разведана, но сейчас вне зоны видимости — показывается затемнённой ("память" игрока).
///   3. В зоне видимости — показывается в обычном цвете.
///
/// Зона видимости — круг радиуса visionRadius вокруг игрока. Стены и деревья
/// перекрывают обзор (линия видимости по клеткам, алгоритм Брезенхэма).
/// Разведанные клетки сохраняются в файл карты (см. TileSaveData.explored).
/// </summary>
public class FogOfWar : MonoBehaviour
{
    public static FogOfWar Instance { get; private set; }

    [Header("Зона видимости")]
    [Tooltip("Радиус обзора игрока в клетках")]
    public int visionRadius = 5;

    [Tooltip("Яркость уже разведанных, но не видимых сейчас клеток (0..1)")]
    [Range(0f, 1f)] public float exploredBrightness = 0.42f;

    private bool[,] _visible;
    private bool[,] _explored;
    private int _width;
    private int _height;

    private void Awake()
    {
        Instance = this;

        GridGenerator grid = GridGenerator.Instance;
        ResetForGrid(grid != null ? grid.width : 0, grid != null ? grid.height : 0);
    }

    private void OnEnable()
    {
        EventBus.Subscribe<PlayerStepTakenEvent>(OnPlayerStepTaken);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<PlayerStepTakenEvent>(OnPlayerStepTaken);
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    // Сброс под новые размеры сетки (новая генерация или загрузка сохранения)
    public void ResetForGrid(int width, int height)
    {
        _width = Mathf.Max(0, width);
        _height = Mathf.Max(0, height);
        _visible = new bool[_width, _height];
        _explored = new bool[_width, _height];
    }

    public bool IsCellVisible(Vector2Int cell)
    {
        if (_visible == null) return false;
        if (cell.x < 0 || cell.y < 0 || cell.x >= _width || cell.y >= _height) return false;
        return _visible[cell.x, cell.y];
    }

    public bool IsCellExplored(Vector2Int cell)
    {
        if (_explored == null) return false;
        if (cell.x < 0 || cell.y < 0 || cell.x >= _width || cell.y >= _height) return false;
        return _explored[cell.x, cell.y];
    }

    public void SetExplored(Vector2Int cell, bool explored)
    {
        if (_explored == null) return;
        if (cell.x < 0 || cell.y < 0 || cell.x >= _width || cell.y >= _height) return;
        _explored[cell.x, cell.y] = explored;
    }

    private void OnPlayerStepTaken(PlayerStepTakenEvent data)
    {
        RecomputeVisibility(data.Position);
    }

    // Пересчитать видимость вокруг текущей клетки игрока
    public void RecomputeVisibility()
    {
        GridController player = FindAnyObjectByType<GridController>();
        if (player != null)
        {
            RecomputeVisibility(player.GridPosition);
        }
        else
        {
            ApplyToTiles();
            EventBus.Publish(new FogOfWarUpdatedEvent());
        }
    }

    public void RecomputeVisibility(Vector2Int origin)
    {
        GridGenerator grid = GridGenerator.Instance;
        if (grid == null) return;

        if (_visible == null || _explored == null || _width != grid.width || _height != grid.height)
        {
            // Размеры сетки изменились (например, загружена другая карта) — пересоздаём массивы,
            // сохраняя то, что успели разведать.
            bool[,] oldExplored = _explored;
            int oldWidth = _width;
            int oldHeight = _height;

            _width = grid.width;
            _height = grid.height;
            _visible = new bool[_width, _height];
            _explored = new bool[_width, _height];

            if (oldExplored != null)
            {
                int copyWidth = Mathf.Min(oldWidth, _width);
                int copyHeight = Mathf.Min(oldHeight, _height);
                for (int x = 0; x < copyWidth; x++)
                {
                    for (int y = 0; y < copyHeight; y++)
                    {
                        _explored[x, y] = oldExplored[x, y];
                    }
                }
            }
        }

        System.Array.Clear(_visible, 0, _visible.Length);

        int radius = Mathf.Max(1, visionRadius);
        int radiusSq = radius * radius;

        for (int dx = -radius; dx <= radius; dx++)
        {
            for (int dy = -radius; dy <= radius; dy++)
            {
                // Круглая зона видимости
                if (dx * dx + dy * dy > radiusSq) continue;

                Vector2Int cell = new Vector2Int(origin.x + dx, origin.y + dy);
                if (!grid.IsInsideGrid(cell)) continue;
                if (!HasLineOfSight(origin, cell)) continue;

                _visible[cell.x, cell.y] = true;
                _explored[cell.x, cell.y] = true;
            }
        }

        // Клетка игрока видна всегда
        if (grid.IsInsideGrid(origin))
        {
            _visible[origin.x, origin.y] = true;
            _explored[origin.x, origin.y] = true;
        }

        ApplyToTiles();
        EventBus.Publish(new FogOfWarUpdatedEvent());
    }

    // Применить состояние тумана ко всем тайлам
    private void ApplyToTiles()
    {
        GridGenerator grid = GridGenerator.Instance;
        if (grid == null || _visible == null) return;

        for (int x = 0; x < _width; x++)
        {
            for (int y = 0; y < _height; y++)
            {
                WorldTile tile = grid.GetTile(x, y);
                if (tile != null)
                {
                    tile.SetVisibility(_visible[x, y], _explored[x, y], exploredBrightness);
                }
            }
        }
    }

    // Линия обзора от игрока к клетке: стены и деревья перекрывают вид.
    // Сама клетка-цель не проверяется — стену/дерево игрок видит, а клетки за ними уже нет.
    private bool HasLineOfSight(Vector2Int from, Vector2Int to)
    {
        GridGenerator grid = GridGenerator.Instance;
        if (grid == null) return false;
        if (from == to) return true;

        int x0 = from.x, y0 = from.y;
        int x1 = to.x, y1 = to.y;
        int dx = Mathf.Abs(x1 - x0);
        int dy = Mathf.Abs(y1 - y0);
        int sx = x0 < x1 ? 1 : -1;
        int sy = y0 < y1 ? 1 : -1;
        int err = dx - dy;
        int x = x0, y = y0;

        int guard = dx + dy + 2;
        while (guard-- > 0)
        {
            if (x == x1 && y == y1) return true;

            int e2 = 2 * err;
            if (e2 > -dy)
            {
                err -= dy;
                x += sx;
            }
            if (e2 < dx)
            {
                err += dx;
                y += sy;
            }

            if (x == x1 && y == y1) return true;

            if (grid.IsCellSightBlocking(new Vector2Int(x, y))) return false;
        }

        return true;
    }
}
