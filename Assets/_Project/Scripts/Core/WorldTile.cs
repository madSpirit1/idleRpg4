using UnityEngine;

public class WorldTile : MonoBehaviour
{
    public TileSaveData Data { get; private set; }

    // Перекрывает ли тайл обзор (стена, дерево)
    public bool BlocksVision { get; private set; }

    private SpriteRenderer _spriteRenderer;
    private Color _baseColor = Color.white;

    // Процедурная картинка дерева (создаётся один раз в рантайме)
    private static Sprite _treeSprite;

    private void Awake()
    {
        _spriteRenderer = GetComponentInChildren<SpriteRenderer>();
    }

    public void Initialize(Vector2Int position, TileDataConfig config)
    {
        Data = new TileSaveData();
        Data.gridPosition = position;
        Data.configName = config.tileName;
        Data.isWalkable = config.isWalkable;
        BlocksVision = config.blocksVision;

        if (_spriteRenderer != null)
        {
            // Берем картинку из конфига. Если там null (нет картинки),
            // SpriteRenderer сохранит тот белый квадрат, который мы укажем в префабе!
            Sprite sprite = config.tileSprite;

            // Для деревьев нет готовой текстуры — рисуем простую иконку кодом
            if (sprite == null && string.Equals(config.tileName, "Tree", System.StringComparison.OrdinalIgnoreCase))
            {
                sprite = TreeSprite;
            }

            if (sprite != null)
            {
                _spriteRenderer.sprite = sprite;
            }

            // Задаем цвет и принудительно выставляем непрозрачность
            _baseColor = config.debugColor;
            _baseColor.a = 1f;
            _spriteRenderer.color = _baseColor;
            _spriteRenderer.enabled = true;
        }
    }

    /// <summary>
    /// Применить состояние тумана войны.
    /// visible — клетка в текущей зоне видимости игрока;
    /// explored — клетку уже видели раньше (показывается затемнённой);
    /// если не видна и не разведана — тайл полностью скрывается.
    /// </summary>
    public void SetVisibility(bool visible, bool explored, float exploredBrightness)
    {
        if (_spriteRenderer == null) return;

        if (visible)
        {
            _spriteRenderer.enabled = true;
            _spriteRenderer.color = _baseColor;
        }
        else if (explored)
        {
            _spriteRenderer.enabled = true;
            float k = Mathf.Clamp01(exploredBrightness);
            _spriteRenderer.color = new Color(_baseColor.r * k, _baseColor.g * k, _baseColor.b * k, 1f);
        }
        else
        {
            _spriteRenderer.enabled = false;
        }
    }

    // =====================================================================
    // Процедурный спрайт дерева (вид сверху: крона + ствол)
    // =====================================================================
    private static Sprite TreeSprite
    {
        get
        {
            if (_treeSprite != null) return _treeSprite;

            const int size = 64;
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.filterMode = FilterMode.Bilinear;
            texture.wrapMode = TextureWrapMode.Clamp;

            Color32[] pixels = new Color32[size * size];
            Color32 transparent = new Color32(0, 0, 0, 0);
            for (int i = 0; i < pixels.Length; i++) pixels[i] = transparent;

            // Ствол (нижняя часть спрайта)
            Color32 trunk = new Color32(96, 64, 36, 255);
            for (int y = 10; y < 30; y++)
            {
                for (int x = 28; x < 36; x++)
                {
                    pixels[y * size + x] = trunk;
                }
            }

            // Крона: несколько перекрывающихся кругов
            DrawCircle(pixels, size, 32f, 36f, 18f, new Color32(34, 104, 42, 255));
            DrawCircle(pixels, size, 22f, 38f, 11f, new Color32(46, 128, 52, 255));
            DrawCircle(pixels, size, 42f, 38f, 11f, new Color32(46, 128, 52, 255));
            DrawCircle(pixels, size, 32f, 47f, 12f, new Color32(64, 156, 66, 255));

            texture.SetPixels32(pixels);
            texture.Apply();

            _treeSprite = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), size);
            _treeSprite.name = "ProceduralTree";
            return _treeSprite;
        }
    }

    private static void DrawCircle(Color32[] pixels, int size, float cx, float cy, float radius, Color32 color)
    {
        int minX = Mathf.Max(0, Mathf.FloorToInt(cx - radius));
        int maxX = Mathf.Min(size - 1, Mathf.CeilToInt(cx + radius));
        int minY = Mathf.Max(0, Mathf.FloorToInt(cy - radius));
        int maxY = Mathf.Min(size - 1, Mathf.CeilToInt(cy + radius));

        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                float dx = x + 0.5f - cx;
                float dy = y + 0.5f - cy;
                if (dx * dx + dy * dy <= radius * radius)
                {
                    pixels[y * size + x] = color;
                }
            }
        }
    }
}
