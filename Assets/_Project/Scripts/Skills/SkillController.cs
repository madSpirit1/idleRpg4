using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// Прицеливание и применение скилов игроком.
///
/// --- Как это работает ---
/// 1. Игрок выбирает скил на панели (клавиша 1-0 или клик) -> SkillSelectedEvent.
/// 2. Скил с selfTarget применяется сразу на игрока (например, "Святой свет").
/// 3. Остальные переходят в режим прицеливания: под курсором на сетке показывается
///    зона действия (паттерн из Skills.json). Зелёный/цветной — можно применить,
///    красный — нельзя (нет ОД, далеко, нет цели, нет линии обзора).
/// 4. ЛКМ по клетке — применить (SkillCastRequestEvent), ПКМ или Esc — отмена.
///    Повторное нажатие клавиши того же скила тоже отменяет прицеливание.
/// 5. Применение списывает ОД (apCost). Если ОД кончились — ход переходит врагам.
/// </summary>
public class SkillController : MonoBehaviour
{
    public static SkillController Instance { get; private set; }

    private GridController _player;
    private Camera _camera;

    private SkillData _activeSkill;
    private Vector2Int _hoveredCell;
    private bool _hasHover;

    private readonly List<GameObject> _previewObjects = new List<GameObject>();
    private static Sprite _cellSprite;

    private GameObject _toastCanvas;
    private GameObject _toastRoot;
    private Text _toastText;
    private float _toastTimer;

    public bool IsTargeting => _activeSkill != null;

    private void Awake()
    {
        Instance = this;
        _player = GetComponent<GridController>();
    }

    private void OnEnable()
    {
        EventBus.Subscribe<SkillSelectedEvent>(OnSkillSelected);
        EventBus.Subscribe<SkillCastRequestEvent>(OnCastRequested);
        EventBus.Subscribe<SkillCancelRequestEvent>(OnCancelRequested);
        EventBus.Subscribe<PlayerTurnStartedEvent>(OnPlayerTurnStarted);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<SkillSelectedEvent>(OnSkillSelected);
        EventBus.Unsubscribe<SkillCastRequestEvent>(OnCastRequested);
        EventBus.Unsubscribe<SkillCancelRequestEvent>(OnCancelRequested);
        EventBus.Unsubscribe<PlayerTurnStartedEvent>(OnPlayerTurnStarted);

        ClearPreview();
        if (_toastCanvas != null)
        {
            Destroy(_toastCanvas);
            _toastCanvas = null;
            _toastRoot = null;
            _toastText = null;
        }
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    private void Start()
    {
        _camera = Camera.main;
        BuildToast();
    }

    private void Update()
    {
        if (_toastTimer > 0f)
        {
            _toastTimer -= Time.unscaledDeltaTime;
            if (_toastTimer <= 0f && _toastRoot != null) _toastRoot.SetActive(false);
        }

        if (DebugConsole.IsOpen) return;
        if (!IsTargeting) return;

        if (_player == null || !_player.CanAct)
        {
            EndTargeting(true);
            return;
        }

        if (_activeSkill.apCost > _player.CurrentActionPoints)
        {
            ShowToast("Недостаточно ОД: нужно " + _activeSkill.apCost);
            EndTargeting(true);
            return;
        }

        EnsureCamera();

        if (TryGetCellUnderPointer(_camera, out Vector2Int hoveredCell))
        {
            if (!_hasHover || hoveredCell != _hoveredCell)
            {
                _hasHover = true;
                _hoveredCell = hoveredCell;
                RebuildPreview();
            }
        }
        else if (_hasHover)
        {
            _hasHover = false;
            ClearPreview();
        }
    }

    // Общая для PlayerInput и превью функция: клетка сетки под курсором мыши.
    // Использует математическую плоскость y=0, поэтому не зависит от коллайдеров.
    public static bool TryGetCellUnderPointer(Camera cam, out Vector2Int cell)
    {
        cell = Vector2Int.zero;
        if (cam == null) return false;

        Mouse mouse = Mouse.current;
        if (mouse == null) return false;

        Ray ray = cam.ScreenPointToRay(mouse.position.ReadValue());
        Plane plane = new Plane(Vector3.up, Vector3.zero);
        if (!plane.Raycast(ray, out float enter)) return false;

        Vector3 point = ray.GetPoint(enter);
        cell = new Vector2Int(Mathf.RoundToInt(point.x), Mathf.RoundToInt(point.z));
        return true;
    }

    private void EnsureCamera()
    {
        if (_camera == null) _camera = Camera.main;
    }

    // =====================================================================
    // Выбор скила / отмена / запрос каста
    // =====================================================================
    private void OnPlayerTurnStarted(PlayerTurnStartedEvent data)
    {
        if (IsTargeting) EndTargeting(true);
    }

    private void OnSkillSelected(SkillSelectedEvent data)
    {
        SkillData skill = SkillDatabase.GetById(data.SkillId);
        if (skill == null) return;

        // Повторный выбор того же скила — отмена прицеливания
        if (IsTargeting && _activeSkill.id == skill.id)
        {
            EndTargeting(true);
            return;
        }

        if (_player == null || !_player.CanAct)
        {
            ShowToast("Сейчас нельзя применить скил");
            if (IsTargeting) EndTargeting(true);
            else EventBus.Publish(new SkillSelectionClearedEvent());
            return;
        }

        if (_player.CurrentActionPoints < skill.apCost)
        {
            ShowToast("Недостаточно ОД: нужно " + skill.apCost + ", осталось " + _player.CurrentActionPoints);
            if (IsTargeting) EndTargeting(true);
            else EventBus.Publish(new SkillSelectionClearedEvent());
            return;
        }

        _player.ClearPendingPath();

        // Скил на себя — применяем сразу, без выбора клетки
        if (skill.selfTarget)
        {
            if (IsTargeting) EndTargeting(false);

            if (!ValidateTarget(skill, _player.GridPosition, out string reason))
            {
                ShowToast(reason);
                EventBus.Publish(new SkillSelectionClearedEvent());
                return;
            }

            ExecuteSkill(skill, _player.GridPosition);
            EventBus.Publish(new SkillSelectionClearedEvent());
            return;
        }

        _activeSkill = skill;

        EnsureCamera();
        _hasHover = TryGetCellUnderPointer(_camera, out _hoveredCell);
        RebuildPreview();

        Debug.Log("Скил выбран: " + skill.name + " (ЛКМ — применить, ПКМ/Esc — отмена)");
    }

    private void OnCancelRequested(SkillCancelRequestEvent data)
    {
        if (IsTargeting) EndTargeting(true);
    }

    private void OnCastRequested(SkillCastRequestEvent data)
    {
        if (!IsTargeting) return;

        SkillData skill = _activeSkill;

        if (!ValidateTarget(skill, data.TargetGridPos, out string reason))
        {
            ShowToast(reason);
            return;
        }

        EndTargeting(true);
        ExecuteSkill(skill, data.TargetGridPos);
    }

    private void EndTargeting(bool notifyPanel)
    {
        _activeSkill = null;
        _hasHover = false;
        ClearPreview();

        if (notifyPanel) EventBus.Publish(new SkillSelectionClearedEvent());
    }

    // =====================================================================
    // Проверка цели и геометрия паттерна
    // =====================================================================
    private bool ValidateTarget(SkillData skill, Vector2Int target, out string reason)
    {
        reason = "";

        if (_player == null || !_player.CanAct)
        {
            reason = "Сейчас не ваш ход";
            return false;
        }

        // Дополнительная проверка фазы хода: скилы доступны только в ход игрока
        if (TurnManager.Instance != null && TurnManager.Instance.currentPhase != TurnManager.TurnPhase.Player)
        {
            reason = "Сейчас не ваш ход";
            return false;
        }

        if (_player.CurrentActionPoints < skill.apCost)
        {
            reason = "Недостаточно ОД: нужно " + skill.apCost;
            return false;
        }

        if (skill.selfTarget) return true;

        Vector2Int origin = _player.GridPosition;
        int distance = Mathf.Max(Mathf.Abs(target.x - origin.x), Mathf.Abs(target.y - origin.y));

        if (distance == 0)
        {
            reason = "Выберите другую клетку";
            return false;
        }

        if (distance > skill.range)
        {
            reason = "Слишком далеко (дальность " + skill.range + ")";
            return false;
        }

        // Нельзя целиться в клетки, скрытые туманом войны
        if (FogOfWar.Instance != null && !FogOfWar.Instance.IsCellVisible(target))
        {
            reason = "Клетка скрыта туманом войны";
            return false;
        }

        if (skill.IsDash)
        {
            if (GetDashCells(skill, target).Count == 0)
            {
                reason = "Нет места для рывка в эту сторону";
                return false;
            }
            return true;
        }

        if (skill.requiresEnemy && GetEnemyAt(target) == null)
        {
            reason = "Нужна цель — враг в выбранной клетке";
            return false;
        }

        if (!GridGenerator.Instance.IsCellWalkable(target))
        {
            reason = "Клетка недоступна";
            return false;
        }

        if (!HasLineOfSight(origin, target))
        {
            reason = "Нет линии обзора";
            return false;
        }

        return true;
    }

    // Клетки, на которые подействует скил при цели target
    private List<Vector2Int> GetAffectedCells(SkillData skill, Vector2Int target)
    {
        if (skill.IsDash) return GetDashCells(skill, target);

        Vector2Int origin = _player.GridPosition;
        Vector2Int anchor = skill.selfTarget ? origin : target;

        List<Vector2Int> result = new List<Vector2Int>();
        int width = skill.PatternWidth;
        int height = skill.PatternHeight;
        if (width <= 0 || height <= 0) return result;

        int centerX = (width - 1) / 2;

        if (skill.Placement == "forward")
        {
            Vector2Int dir = DirectionTo(origin, anchor);
            if (dir == Vector2Int.zero) return result;

            // Перпендикуляр к направлению взгляда (для ширины конуса/линии)
            Vector2Int perp = new Vector2Int(dir.y, -dir.x);

            for (int row = 0; row < height; row++)
            {
                // Последняя строка паттерна — у самой цели, верхние строки — дальше от игрока
                int forward = (height - 1) - row;

                for (int col = 0; col < width; col++)
                {
                    if (!skill.IsCellAffected(col, row)) continue;

                    Vector2Int cell = anchor + dir * forward + perp * (col - centerX);
                    if (IsInsideGrid(cell) && !result.Contains(cell)) result.Add(cell);
                }
            }
        }
        else
        {
            // "center": центральная клетка паттерна ставится на цель
            int centerY = (height - 1) / 2;

            for (int row = 0; row < height; row++)
            {
                for (int col = 0; col < width; col++)
                {
                    if (!skill.IsCellAffected(col, row)) continue;

                    Vector2Int cell = anchor + new Vector2Int(col - centerX, row - centerY);
                    if (IsInsideGrid(cell) && !result.Contains(cell)) result.Add(cell);
                }
            }
        }

        return result;
    }

    // Клетки рывка: от игрока в сторону цели до стены/врага (клетка врага включается)
    private List<Vector2Int> GetDashCells(SkillData skill, Vector2Int target)
    {
        List<Vector2Int> cells = new List<Vector2Int>();
        Vector2Int dir = DirectionTo(_player.GridPosition, target);
        if (dir == Vector2Int.zero) return cells;

        Vector2Int current = _player.GridPosition;
        for (int step = 0; step < skill.range; step++)
        {
            Vector2Int next = current + dir;
            if (!GridGenerator.Instance.IsCellWalkable(next)) break;

            cells.Add(next);

            if (GetEnemyAt(next) != null) break; // рывок заканчивается на первом враге
            current = next;
        }

        return cells;
    }

    private static Vector2Int DirectionTo(Vector2Int from, Vector2Int to)
    {
        return new Vector2Int(
            Mathf.Clamp(to.x - from.x, -1, 1),
            Mathf.Clamp(to.y - from.y, -1, 1));
    }

    private static bool IsInsideGrid(Vector2Int cell)
    {
        GridGenerator grid = GridGenerator.Instance;
        if (grid == null) return false;
        return cell.x >= 0 && cell.x < grid.width && cell.y >= 0 && cell.y < grid.height;
    }

    // Линия обзора по клеткам (алгоритм Брезенхэма). Непроходимые клетки (стены, вода) перекрывают обзор.
    private static bool HasLineOfSight(Vector2Int from, Vector2Int to)
    {
        int x0 = from.x, y0 = from.y;
        int x1 = to.x, y1 = to.y;
        int dx = Mathf.Abs(x1 - x0);
        int dy = Mathf.Abs(y1 - y0);
        int sx = x0 < x1 ? 1 : -1;
        int sy = y0 < y1 ? 1 : -1;
        int err = dx - dy;
        int x = x0, y = y0;

        while (true)
        {
            if (x == x1 && y == y1) return true;

            if (!(x == x0 && y == y0))
            {
                if (!GridGenerator.Instance.IsCellWalkable(new Vector2Int(x, y))) return false;
            }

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
        }
    }

    // =====================================================================
    // Применение скила
    // =====================================================================
    private void ExecuteSkill(SkillData skill, Vector2Int target)
    {
        Vector2Int origin = _player.GridPosition;
        List<Vector2Int> cells = GetAffectedCells(skill, target);

        int hitCount = 0;
        int totalDamage = 0;
        bool killedAny = false;
        int healed = 0;

        // Лечение игрока: каст на себя или игрок стоит в зоне действия
        if (skill.healAmount > 0 && (skill.selfTarget || cells.Contains(origin)))
        {
            Health playerHealth = _player.GetComponent<Health>();
            if (playerHealth != null && !playerHealth.IsDead)
            {
                int before = playerHealth.CurrentHp;
                playerHealth.Heal(skill.healAmount);
                healed = playerHealth.CurrentHp - before;
            }
        }

        if (skill.IsDash)
        {
            Vector2Int dir = DirectionTo(origin, target);
            if (dir != Vector2Int.zero)
            {
                Vector2Int current = origin;

                for (int step = 0; step < skill.range; step++)
                {
                    Vector2Int next = current + dir;
                    if (!GridGenerator.Instance.IsCellWalkable(next)) break;

                    EnemyAI enemy = GetEnemyAt(next);
                    if (enemy != null)
                    {
                        if (skill.damage > 0 && DealDamage(enemy, skill.damage))
                        {
                            hitCount++;
                            totalDamage += skill.damage;
                        }

                        if (IsEnemyAlive(enemy)) TryKnockback(enemy, dir);
                        else killedAny = true;
                        break;
                    }

                    current = next;
                }

                if (current != origin) _player.MoveInstantly(current);
            }
        }
        else
        {
            bool hasCombatEffect = skill.damage > 0
                || (skill.dotDamage > 0 && skill.dotTurns > 0)
                || skill.slowTurns > 0
                || skill.freezeTurns > 0
                || !string.IsNullOrEmpty(skill.removeDotType);

            if (hasCombatEffect && cells.Count > 0)
            {
                EnemyAI freezeTarget = null;
                float freezeBestDistance = float.MaxValue;

                EnemyAI[] enemies = FindObjectsByType<EnemyAI>(FindObjectsInactive.Exclude);

                for (int i = 0; i < enemies.Length; i++)
                {
                    EnemyAI enemy = enemies[i];
                    if (!IsEnemyAlive(enemy)) continue;
                    if (!cells.Contains(enemy.GridPosition)) continue;

                    bool killed = false;
                    if (skill.damage > 0)
                    {
                        killed = DealDamage(enemy, skill.damage);
                        hitCount++;
                        totalDamage += skill.damage;
                        if (killed) killedAny = true;
                    }

                    if (killed) continue;

                    bool nearestFreeze = skill.freezeTurns > 0 && skill.freezeNearestOnly;

                    ApplyStatus(enemy, skill, nearestFreeze);

                    if (nearestFreeze)
                    {
                        float d = (enemy.GridPosition - target).sqrMagnitude;
                        if (d < freezeBestDistance)
                        {
                            freezeBestDistance = d;
                            freezeTarget = enemy;
                        }
                    }
                }

                if (freezeTarget != null)
                {
                    GetOrAddStatus(freezeTarget).ApplyFreeze(skill.freezeTurns);
                }
            }
        }

        int apCost = skill.apCost;
        if (skill.refundApOnKill && killedAny)
        {
            apCost = Mathf.Max(0, apCost - 1);
        }

        _player.SpendActionPoints(apCost);

        // Итоговое сообщение игроку
        string summary = skill.name;
        List<string> parts = new List<string>();
        if (hitCount > 0) parts.Add("задето врагов: " + hitCount + ", урон: " + totalDamage);
        if (healed > 0) parts.Add("лечение: +" + healed + " HP");
        if (skill.refundApOnKill && killedAny) parts.Add("возвращено 1 ОД");
        if (parts.Count > 0) summary += " — " + string.Join(", ", parts);

        Debug.Log(summary);
        ShowToast(summary);
    }

    private bool DealDamage(EnemyAI enemy, int amount)
    {
        if (enemy == null || amount <= 0) return false;

        Health health = enemy.GetComponent<Health>();
        if (health == null || health.IsDead) return false;

        EventBus.Publish(new DamageEvent { Target = enemy.gameObject, Amount = amount });
        return health.IsDead;
    }

    private void TryKnockback(EnemyAI enemy, Vector2Int dir)
    {
        if (enemy == null) return;

        Vector2Int destination = enemy.GridPosition + dir;
        if (destination == _player.GridPosition) return;
        if (!GridGenerator.Instance.IsCellWalkable(destination)) return;
        if (GetEnemyAt(destination) != null) return;

        Vector2Int from = enemy.GridPosition;
        enemy.PlaceOnCell(destination);
        Debug.Log("Враг отброшен с клетки " + from + " на клетку " + destination);
    }

    private static void ApplyStatus(EnemyAI enemy, SkillData skill, bool skipFreeze)
    {
        bool hasDot = skill.dotDamage > 0 && skill.dotTurns > 0;
        bool hasSlow = skill.slowTurns > 0;
        bool hasFreeze = !skipFreeze && skill.freezeTurns > 0;
        bool hasRemove = !string.IsNullOrEmpty(skill.removeDotType);

        if (!hasDot && !hasSlow && !hasFreeze && !hasRemove) return;

        EnemyStatus status = GetOrAddStatus(enemy);
        if (hasRemove) status.RemoveDot(skill.removeDotType);
        if (hasDot) status.ApplyDot(skill.dotDamage, skill.dotTurns, skill.dotType);
        if (hasSlow) status.ApplySlow(skill.slowTurns);
        if (hasFreeze) status.ApplyFreeze(skill.freezeTurns);
    }

    private static EnemyStatus GetOrAddStatus(EnemyAI enemy)
    {
        EnemyStatus status = enemy.GetComponent<EnemyStatus>();
        if (status == null) status = enemy.gameObject.AddComponent<EnemyStatus>();
        return status;
    }

    private static EnemyAI GetEnemyAt(Vector2Int cell)
    {
        EnemyAI[] enemies = Object.FindObjectsByType<EnemyAI>(FindObjectsInactive.Exclude);
        for (int i = 0; i < enemies.Length; i++)
        {
            if (IsEnemyAlive(enemies[i]) && enemies[i].GridPosition == cell)
            {
                return enemies[i];
            }
        }
        return null;
    }

    private static bool IsEnemyAlive(EnemyAI enemy)
    {
        if (enemy == null) return false;
        Health health = enemy.GetComponent<Health>();
        return health == null || !health.IsDead;
    }

    // =====================================================================
    // Превью зоны действия на сетке
    // =====================================================================
    private void RebuildPreview()
    {
        ClearPreview();
        if (_activeSkill == null || _player == null || !_hasHover) return;

        Vector2Int target = _hoveredCell;
        bool valid = ValidateTarget(_activeSkill, target, out string ignoredReason);

        List<Vector2Int> cells = GetAffectedCells(_activeSkill, target);

        Color color = valid ? DamageTypeColor(_activeSkill.damageType) : new Color(0.92f, 0.28f, 0.24f);
        color.a = 0.45f;

        if (cells.Count == 0)
        {
            // Некуда применить — показываем хотя бы красную клетку под курсором
            cells.Add(target);
        }

        for (int i = 0; i < cells.Count; i++)
        {
            CreatePreviewCell(cells[i], color, cells[i] == target);
        }
    }

    private void CreatePreviewCell(Vector2Int cell, Color color, bool isTarget)
    {
        GameObject preview = new GameObject("SkillPreview");
        preview.transform.position = new Vector3(cell.x, 0.065f, cell.y);
        preview.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
        float scale = isTarget ? 0.94f : 0.84f;
        preview.transform.localScale = new Vector3(scale, scale, 1f);

        SpriteRenderer spriteRenderer = preview.AddComponent<SpriteRenderer>();
        spriteRenderer.sprite = CellSprite;
        spriteRenderer.color = isTarget
            ? new Color(color.r, color.g, color.b, Mathf.Min(1f, color.a + 0.2f))
            : color;
        spriteRenderer.sortingOrder = 20;

        _previewObjects.Add(preview);
    }

    private void ClearPreview()
    {
        for (int i = 0; i < _previewObjects.Count; i++)
        {
            if (_previewObjects[i] != null) Destroy(_previewObjects[i]);
        }
        _previewObjects.Clear();
    }

    private static Sprite CellSprite
    {
        get
        {
            if (_cellSprite != null) return _cellSprite;

            const int size = 64;
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.filterMode = FilterMode.Bilinear;
            texture.wrapMode = TextureWrapMode.Clamp;

            Color32[] pixels = new Color32[size * size];
            float half = size * 0.5f;
            float radius = 14f;
            float straight = half - radius;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f - half;
                    float py = y + 0.5f - half;
                    float dx = Mathf.Max(Mathf.Abs(px) - straight, 0f);
                    float dy = Mathf.Max(Mathf.Abs(py) - straight, 0f);
                    float distance = Mathf.Sqrt(dx * dx + dy * dy) - radius;
                    float alpha = Mathf.Clamp01(0.5f - distance);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply();

            _cellSprite = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), size);
            _cellSprite.name = "SkillPreviewCell";
            return _cellSprite;
        }
    }

    private static Color DamageTypeColor(string damageType)
    {
        switch ((damageType ?? string.Empty).ToLowerInvariant())
        {
            case "physical": return new Color(0.96f, 0.96f, 0.88f);
            case "fire": return new Color(1f, 0.55f, 0.22f);
            case "ice": return new Color(0.45f, 0.82f, 1f);
            case "poison": return new Color(0.55f, 0.95f, 0.35f);
            case "holy": return new Color(1f, 0.92f, 0.45f);
            case "dark": return new Color(0.78f, 0.55f, 1f);
            default: return new Color(0.9f, 0.9f, 0.9f);
        }
    }

    // =====================================================================
    // Всплывающее сообщение сверху экрана
    // =====================================================================
    private void BuildToast()
    {
        // Canvas создаём в корне сцены, чтобы трансформация игрока (поворот фишки) его не затрагивала
        GameObject canvasObject = new GameObject("~SkillToastCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        _toastCanvas = canvasObject;

        Canvas canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 31000;

        CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1600f, 900f);
        scaler.matchWidthOrHeight = 1f;

        GameObject panelObject = new GameObject("Toast", typeof(RectTransform), typeof(Image));
        panelObject.transform.SetParent(canvasObject.transform, false);

        Image background = panelObject.GetComponent<Image>();
        background.sprite = UiSprites.RoundedRect;
        background.type = Image.Type.Sliced;
        background.color = new Color(0.06f, 0.07f, 0.09f, 0.92f);
        background.raycastTarget = false;

        RectTransform panelRect = background.rectTransform;
        panelRect.anchorMin = new Vector2(0.5f, 1f);
        panelRect.anchorMax = new Vector2(0.5f, 1f);
        panelRect.pivot = new Vector2(0.5f, 1f);
        panelRect.anchoredPosition = new Vector2(0f, -24f);
        panelRect.sizeDelta = new Vector2(680f, 44f);

        GameObject textObject = new GameObject("Text", typeof(RectTransform), typeof(Text));
        textObject.transform.SetParent(panelObject.transform, false);

        _toastText = textObject.GetComponent<Text>();
        _toastText.font = UiSprites.DefaultFont;
        _toastText.fontSize = 17;
        _toastText.alignment = TextAnchor.MiddleCenter;
        _toastText.color = new Color(0.95f, 0.95f, 0.9f, 1f);
        _toastText.raycastTarget = false;
        _toastText.supportRichText = false;
        _toastText.horizontalOverflow = HorizontalWrapMode.Overflow;
        _toastText.verticalOverflow = VerticalWrapMode.Truncate;

        RectTransform textRect = _toastText.rectTransform;
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(14f, 0f);
        textRect.offsetMax = new Vector2(-14f, 0f);

        _toastRoot = panelObject;
        _toastRoot.SetActive(false);
    }

    private void ShowToast(string message)
    {
        if (string.IsNullOrEmpty(message)) return;

        if (_toastRoot == null) BuildToast();

        _toastText.text = message;
        _toastRoot.SetActive(true);
        _toastTimer = 2.5f;
    }
}
