using UnityEngine;
using System.Collections.Generic;
using System.IO;

public class GridGenerator : MonoBehaviour
{
    public static GridGenerator Instance { get; private set; }

    [Header("Grid Size")]
    public int width = 24;
    public int height = 24;

    [Header("Prefabs")]
    public GameObject tilePrefab; 
    public List<TileDataConfig> availableTiles; 

    [Header("Генерация карты")]
    [Tooltip("Шанс горы на клетку (0..1). Остальная часть карты — трава.")]
    [Range(0f, 1f)] public float wallChance = 0.06f;
    [Tooltip("Шанс воды на клетку (0..1).")]
    [Range(0f, 1f)] public float waterChance = 0.05f;
    [Tooltip("Шанс дерева на клетку (0..1). Деревья непроходимы и перекрывают обзор.")]
    [Range(0f, 1f)] public float treeChance = 0.08f;
    [Tooltip("Гарантировать, что вся проходимая земля соединена в один массив (проходы везде).")]
    public bool ensureLandConnectivity = true;
    [Tooltip("Сколько клеток вокруг старта игрока (0,0) всегда оставлять травой без препятствий.")]
    [Range(1, 5)] public int spawnClearRadius = 2;

    private static readonly Vector2Int[] AllDirections =
    {
        new Vector2Int(0, 1), new Vector2Int(0, -1), new Vector2Int(1, 0), new Vector2Int(-1, 0),
        new Vector2Int(1, 1), new Vector2Int(-1, 1), new Vector2Int(1, -1), new Vector2Int(-1, -1)
    };

    private WorldTile[,] _gridArray;
    private string _savePath;

    private void Awake()
    {
        if (Instance == null) Instance = this;
        else Destroy(gameObject);

        _gridArray = new WorldTile[width, height];
        
        // Файл сохранения будет лежать в корневой папке проекта/билда
        _savePath = Path.Combine(Application.persistentDataPath, "grid_save.json");

        // Туман войны живёт на том же объекте, что и сетка
        if (Instance == this && GetComponent<FogOfWar>() == null)
        {
            gameObject.AddComponent<FogOfWar>();
        }
    }

    private void Start()
    {
        // Если сохранение уже существует — загружаем его, иначе генерируем случайную карту
        // if (File.Exists(_savePath))
        // {
            // LoadGrid();
        // }
        // else
        // {
            GenerateRandomGrid();
            // ВАЖНО: Карта гарантированно построена. Теперь безопасно вызываем спавн врагов!
            if (EnemySpawner.Instance != null)
            {
                EnemySpawner.Instance.SpawnEnemiesOnReadyGrid();
            }

            // Первый пересчёт тумана войны: открываем клетки вокруг игрока
            if (FogOfWar.Instance != null)
            {
                FogOfWar.Instance.RecomputeVisibility();
            }
        // }
    }

    // private void GenerateRandomGrid()
    // {
    //     if (availableTiles == null || availableTiles.Count == 0) return;
    //
    //     for (int x = 0; !(x >= width); x++)
    //     {
    //         for (int z = 0; !(z >= height); z++)
    //         {
    //             SpawnTileAt(x, z, availableTiles[Random.Range(0, availableTiles.Count)]);
    //         }
    //     }
    // }

    private void SpawnTileAt(int x, int z, TileDataConfig config, bool explored = false)
    {
        Vector2Int currentPos = new Vector2Int(x, z);
        Vector3 spawnPos = new Vector3((float)x, 0f, (float)z);

        GameObject newTileObj = Instantiate(tilePrefab, spawnPos, Quaternion.identity, transform);
        WorldTile worldTile = newTileObj.GetComponent<WorldTile>();

        if (worldTile != null)
        {
            worldTile.Initialize(currentPos, config);
            worldTile.Data.explored = explored;
            _gridArray[x, z] = worldTile;

            if (explored && FogOfWar.Instance != null)
            {
                FogOfWar.Instance.SetExplored(currentPos, true);
            }
        }
    }

    // --- СИСТЕМА СОХРАНЕНИЯ ---
    public void SaveGrid()
    {
        GridSaveWrapper wrapper = new GridSaveWrapper();
        wrapper.width = width;
        wrapper.height = height;

        for (int x = 0; !(x >= width); x++)
        {
            for (int z = 0; !(z >= height); z++)
            {
                WorldTile tile = _gridArray[x, z];
                if (tile != null && tile.Data != null)
                {
                    // Сохраняем, была ли клетка уже разведана (туман войны)
                    if (FogOfWar.Instance != null)
                    {
                        tile.Data.explored = FogOfWar.Instance.IsCellExplored(new Vector2Int(x, z));
                    }
                    wrapper.tiles.Add(tile.Data);
                }
            }
        }

        string json = JsonUtility.ToJson(wrapper, true);
        File.WriteAllText(_savePath, json);
        Debug.Log("Карта успешно сохранена в: " + _savePath);
    }

    // --- СИСТЕМА ЗАГРУЗКИ ---
    public void LoadGrid()
    {
        if (!File.Exists(_savePath))
        {
            Debug.LogWarning("Файл сохранения не найден!");
            return;
        }

        // 1. Уничтожаем старые объекты тайлов на сцене
        for (int x = 0; !(x >= width); x++)
        {
            for (int z = 0; !(z >= height); z++)
            {
                if (_gridArray[x, z] != null)
                {
                    Destroy(_gridArray[x, z].gameObject);
                    _gridArray[x, z] = null;
                }
            }
        }

        // 2. Читаем данные из файла
        string json = File.ReadAllText(_savePath);
        GridSaveWrapper wrapper = JsonUtility.FromJson<GridSaveWrapper>(json);

        // Обновляем размеры сетки под загруженные данные
        width = wrapper.width;
        height = wrapper.height;
        _gridArray = new WorldTile[width, height];

        // Готовим туман войны под новый размер карты
        if (FogOfWar.Instance != null)
        {
            FogOfWar.Instance.ResetForGrid(width, height);
        }

        // 3. Восстанавливаем тайлы по их свойствам
        foreach (TileSaveData tileData in wrapper.tiles)
        {
            // Ищем нужный конфиг по имени, которое сохранили
            TileDataConfig savedConfig = availableTiles.Find(c => c.tileName == tileData.configName);
            
            if (savedConfig != null)
            {
                SpawnTileAt(tileData.gridPosition.x, tileData.gridPosition.y, savedConfig, tileData.explored);
            }
            else
            {
                // Запасной вариант, если конфиг удалили из проекта — спавним первый доступный
                SpawnTileAt(tileData.gridPosition.x, tileData.gridPosition.y, availableTiles[0], tileData.explored);
            }
        }

        // 4. Пересчитываем видимость вокруг игрока
        if (FogOfWar.Instance != null)
        {
            FogOfWar.Instance.RecomputeVisibility();
        }

        Debug.Log("Карта успешно загружена из файла!");
    }

    // public bool IsCellWalkable(Vector2Int targetPos)
    // {
    //     bool isXInside = (targetPos.x >= 0 && !(targetPos.x >= width));
    //     bool isYInside = (targetPos.y >= 0 && !(targetPos.y >= height));
    //
    //     if (isXInside && isYInside)
    //     {
    //         WorldTile tile = _gridArray[targetPos.x, targetPos.y];
    //         if (tile != null && tile.Data != null) return tile.Data.isWalkable;
    //     }
    //     return false; 
    // }
    // private void Awake()
    // {
    //     if (Instance == null) 
    //     {
    //         Instance = this;
    //     }
    //     else 
    //     {
    //         Destroy(gameObject);
    //     }
    //
    //     _gridArray = new WorldTile[width, height];
    // }

    // private void Start()
    // {
    //     GenerateRandomGrid();
    // }

    private void GenerateRandomGrid()
    {
        if (availableTiles == null || availableTiles.Count == 0)
        {
            Debug.LogError("List availableTiles is empty!");
            return;
        }

        // Ищем конфиги по именам, чтобы генерация не зависела от порядка в списке сцены
        TileDataConfig grass = FindTileByName("Grass");
        if (grass == null) grass = FindTileByWalkability(true);
        if (grass == null) grass = availableTiles[0];

        TileDataConfig wall = FindTileByName("Wall");
        if (wall == null) wall = FindTileByWalkability(false);

        TileDataConfig water = FindTileByName("Water");
        if (water == null) water = FindTileByWalkability(false);
        if (water == wall) water = null;

        TileDataConfig tree = FindTileByName("Tree");
        if (tree == null)
        {
            // Если ассет Tree.asset ещё не добавлен в список сцены — создаём конфиг на лету
            tree = ScriptableObject.CreateInstance<TileDataConfig>();
            tree.tileName = "Tree";
            tree.isWalkable = false;
            tree.blocksVision = true;
            tree.debugColor = Color.white;
        }

        // 0. Готовим массивы тумана войны под размер карты
        if (FogOfWar.Instance != null)
        {
            FogOfWar.Instance.ResetForGrid(width, height);
        }

        // 1. Сначала вся карта — трава (проходимая земля)
        TileDataConfig[,] map = new TileDataConfig[width, height];
        for (int x = 0; x < width; x++)
        {
            for (int z = 0; z < height; z++)
            {
                map[x, z] = grass;
            }
        }

        // 2. Редко расставляем горы, воду и деревья
        float wallLimit = Mathf.Clamp01(wallChance);
        float waterLimit = wallLimit + Mathf.Clamp01(waterChance);
        float treeLimit = waterLimit + Mathf.Clamp01(treeChance);

        int clearRadius = Mathf.Max(1, spawnClearRadius);
        for (int x = 0; x < width; x++)
        {
            for (int z = 0; z < height; z++)
            {
                // Стартовая поляна вокруг игрока (0,0) всегда остаётся травой
                if (x <= clearRadius && z <= clearRadius) continue;

                float roll = Random.value;
                if (wall != null && roll < wallLimit)
                {
                    map[x, z] = wall;
                }
                else if (water != null && roll < waterLimit)
                {
                    map[x, z] = water;
                }
                else if (roll < treeLimit)
                {
                    map[x, z] = tree;
                }
            }
        }

        // 3. Прорубаем проходы, если какой-то участок земли оказался отрезан
        if (ensureLandConnectivity)
        {
            EnsureLandConnected(map, grass);
        }

        // 4. Создаём тайлы по готовой карте
        for (int x = 0; x < width; x++)
        {
            for (int z = 0; z < height; z++)
            {
                SpawnTileAt(x, z, map[x, z]);
            }
        }
    }

    private TileDataConfig FindTileByName(string tileName)
    {
        for (int i = 0; i < availableTiles.Count; i++)
        {
            TileDataConfig config = availableTiles[i];
            if (config == null) continue;
            if (string.Equals(config.tileName, tileName, System.StringComparison.OrdinalIgnoreCase)) return config;
        }
        return null;
    }

    private TileDataConfig FindTileByWalkability(bool walkable)
    {
        for (int i = 0; i < availableTiles.Count; i++)
        {
            TileDataConfig config = availableTiles[i];
            if (config != null && config.isWalkable == walkable) return config;
        }
        return null;
    }

    // Делает так, чтобы любая проходимая клетка была достижима из стартовой (0,0)
    private void EnsureLandConnected(TileDataConfig[,] map, TileDataConfig grass)
    {
        Vector2Int start = new Vector2Int(0, 0);
        map[start.x, start.y] = grass;

        bool[,] reachable = FloodFillWalkable(map, start);

        int safety = width * height * 4;
        while (safety > 0)
        {
            safety--;

            Vector2Int island = FindUnreachableWalkable(map, reachable);
            if (island.x < 0) return; // вся земля в одном массиве

            CarvePathToReachable(map, grass, island, reachable);
            reachable = FloodFillWalkable(map, start);
        }
    }

    // Обход проходимых клеток в 8 направлений (как ходят игрок и враги)
    private bool[,] FloodFillWalkable(TileDataConfig[,] map, Vector2Int start)
    {
        bool[,] visited = new bool[width, height];
        Queue<Vector2Int> queue = new Queue<Vector2Int>();

        visited[start.x, start.y] = true;
        queue.Enqueue(start);

        while (queue.Count > 0)
        {
            Vector2Int current = queue.Dequeue();

            for (int i = 0; i < AllDirections.Length; i++)
            {
                Vector2Int next = current + AllDirections[i];
                if (!IsInsideGrid(next)) continue;
                if (visited[next.x, next.y]) continue;
                if (!map[next.x, next.y].isWalkable) continue;

                visited[next.x, next.y] = true;
                queue.Enqueue(next);
            }
        }

        return visited;
    }

    private Vector2Int FindUnreachableWalkable(TileDataConfig[,] map, bool[,] reachable)
    {
        for (int x = 0; x < width; x++)
        {
            for (int z = 0; z < height; z++)
            {
                if (map[x, z].isWalkable && !reachable[x, z]) return new Vector2Int(x, z);
            }
        }
        return new Vector2Int(-1, -1);
    }

    // Ищет кратчайший путь от отрезанного участка до достижимой земли (сквозь горы/воду)
    // и превращает его в траву — получается сухопутный проход.
    private void CarvePathToReachable(TileDataConfig[,] map, TileDataConfig grass, Vector2Int from, bool[,] reachable)
    {
        Queue<Vector2Int> queue = new Queue<Vector2Int>();
        Dictionary<Vector2Int, Vector2Int> cameFrom = new Dictionary<Vector2Int, Vector2Int>();

        queue.Enqueue(from);
        cameFrom[from] = from;

        Vector2Int target = from;

        while (queue.Count > 0)
        {
            Vector2Int current = queue.Dequeue();
            if (reachable[current.x, current.y])
            {
                target = current;
                break;
            }

            for (int i = 0; i < AllDirections.Length; i++)
            {
                Vector2Int next = current + AllDirections[i];
                if (!IsInsideGrid(next)) continue;
                if (cameFrom.ContainsKey(next)) continue;

                cameFrom[next] = current;
                queue.Enqueue(next);
            }
        }

        Vector2Int cell = target;
        while (true)
        {
            map[cell.x, cell.y] = grass;
            if (cell == from) break;
            cell = cameFrom[cell];
        }
    }

    public bool IsInsideGrid(Vector2Int cell)
    {
        return cell.x >= 0 && cell.x < width && cell.y >= 0 && cell.y < height;
    }

    // Тайл по координатам клетки (null, если клетка вне карты)
    public WorldTile GetTile(int x, int z)
    {
        if (x < 0 || x >= width || z < 0 || z >= height) return null;
        return _gridArray[x, z];
    }

    // Перекрывает ли клетка обзор (стена, дерево). За пределами карты — перекрывает
    public bool IsCellSightBlocking(Vector2Int cell)
    {
        if (!IsInsideGrid(cell)) return true;
        WorldTile tile = _gridArray[cell.x, cell.y];
        return tile == null || tile.BlocksVision;
    }

    public bool IsCellWalkable(Vector2Int targetPos)
    {
        // Защищенная проверка границ без использования знака "меньше"
        bool isXLeftValid = (targetPos.x >= 0);
        bool isXRightValid = !(targetPos.x >= width);
        
        bool isYBottomValid = (targetPos.y >= 0);
        bool isYTopValid = !(targetPos.y >= height);

        if (isXLeftValid && isXRightValid && isYBottomValid && isYTopValid)
        {
            WorldTile tile = _gridArray[targetPos.x, targetPos.y];
            if (tile != null && tile.Data != null)
            {
                return tile.Data.isWalkable;
            }
        }
        
        return false; 
    }
}