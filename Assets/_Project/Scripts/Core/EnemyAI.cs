using UnityEngine;
using System.Collections;
using System.Collections.Generic;

public class EnemyAI : MonoBehaviour
{
    [Header("JSON Settings")]
    public string enemyTypeID = "bandit"; // Перезапишется спавнером при создании кодом
    public float moveSpeed = 4f;

    // Клетки, на которые враги уже шагают в этом ходу: другие враги их обходят,
    // чтобы две фишки не вставали на одну клетку.
    private static readonly Dictionary<EnemyAI, Vector2Int> ReservedSteps = new Dictionary<EnemyAI, Vector2Int>();

    private static readonly Vector2Int[] MoveDirections =
    {
        new Vector2Int(0, 1), new Vector2Int(0, -1), new Vector2Int(1, 0), new Vector2Int(-1, 0),
        new Vector2Int(1, 1), new Vector2Int(-1, 1), new Vector2Int(1, -1), new Vector2Int(-1, -1)
    };

    private EnemyStats _stats;
    private Vector2Int _currentGridPos;
    private bool _isMoving = false;
    private SpriteRenderer _spriteRenderer;

    // Визуал врага скрывается, когда его клетка вне зоны видимости игрока (туман войны)
    private Renderer[] _renderers;
    private bool _visibleInFog = true;

    // Логическая клетка врага (не мировая позиция — она меняется во время шага)
    public Vector2Int GridPosition => _currentGridPos;

    private void Awake()
    {
        // Ищем отрисовщик спрайтов на фишке или в ее дочерних объектах
        _spriteRenderer = GetComponentInChildren<SpriteRenderer>();
        _renderers = GetComponentsInChildren<Renderer>(true);

        // Контейнер временных эффектов (кровотечение, яд, замедление, заморозка)
        if (GetComponent<EnemyStatus>() == null)
        {
            gameObject.AddComponent<EnemyStatus>();
        }
    }

    private void OnEnable()
    {
        EventBus.Subscribe<EnemyTurnStartedEvent>(OnEnemyTurnStarted);
        EventBus.Subscribe<FogOfWarUpdatedEvent>(OnFogOfWarUpdated);
    }

    private void OnDisable()
    {
        // Важно: убитый враг уничтожается, и без отписки его обработчик
        // остался бы в EventBus и ломал бы следующие ходы врагов.
        EventBus.Unsubscribe<EnemyTurnStartedEvent>(OnEnemyTurnStarted);
        EventBus.Unsubscribe<FogOfWarUpdatedEvent>(OnFogOfWarUpdated);
        ReservedSteps.Remove(this);
    }

    private void Start()
    {
        _stats = EnemyDatabase.GetStats(enemyTypeID);
        if (_stats != null)
        {
            Debug.Log(LocalizationManager.Get("log_spawn") + " " + _stats.EnemyName + " (" + _stats.Race + ")! HP: " + _stats.maxHp);
        }

        // 1. Считаем позицию на сетке
        _currentGridPos = new Vector2Int(Mathf.RoundToInt(transform.position.x), Mathf.RoundToInt(transform.position.z));
    
        // 2. Выравниваем физическую позицию
        transform.position = new Vector3((float)_currentGridPos.x, 0.1f, (float)_currentGridPos.y);
    
        // ЖЕЛЕЗОБЕТОННЫЙ ПОВОРОТ: принудительно кладем фишку плашмя на пол кодом при старте!
        transform.rotation = Quaternion.Euler(90f, 0f, 0f);

        RefreshFogVisibility();
    }

    // Ставит врага на конкретную клетку сразу после Instantiate (Start еще не успел выполниться).
    // Нужно, чтобы позиция была корректной для проверок занятости и для консоли.
    public void PlaceOnCell(Vector2Int cell)
    {
        _currentGridPos = cell;
        transform.position = new Vector3((float)cell.x, 0.1f, (float)cell.y);
        transform.rotation = Quaternion.Euler(90f, 0f, 0f);
        RefreshFogVisibility();
    }

    // =====================================================================
    // Туман войны: враг виден только на клетках в зоне видимости игрока
    // =====================================================================
    private void OnFogOfWarUpdated(FogOfWarUpdatedEvent data)
    {
        RefreshFogVisibility();
    }

    private void RefreshFogVisibility()
    {
        bool visible = FogOfWar.Instance == null || FogOfWar.Instance.IsCellVisible(_currentGridPos);
        if (visible == _visibleInFog) return;

        _visibleInFog = visible;
        if (_renderers == null) return;

        for (int i = 0; i < _renderers.Length; i++)
        {
            if (_renderers[i] != null) _renderers[i].enabled = visible;
        }
    }

    // ВЫЗЫВАЕТСЯ ПРИ СТАРТЕ ИЛИ СПАВНЕ КОДОМ
    public void InitializeEnemy(string typeID)
    {
        enemyTypeID = typeID;
        _stats = EnemyDatabase.GetStats(enemyTypeID);
    
        if (_stats != null)
        {
            // Настраиваем здоровье врага из JSON параметров бандита
            Health hpComponent = GetComponent<Health>();
            if (hpComponent != null)
            {
                hpComponent.InitializeHp(_stats.maxHp);
            }

            if (_spriteRenderer != null && !string.IsNullOrEmpty(_stats.textureName))
            {
                Sprite loadedSprite = Resources.Load<Sprite>(_stats.textureName);
                if (loadedSprite != null) _spriteRenderer.sprite = loadedSprite;
            }

            Debug.Log(LocalizationManager.Get("log_spawn") + " " + _stats.EnemyName + " (" + _stats.Race + ")! HP: " + _stats.maxHp);
        }
    }
    
    
    private void OnEnemyTurnStarted(EnemyTurnStartedEvent data)
    {
        EnemyStatus status = GetComponent<EnemyStatus>();
        Health health = GetComponent<Health>();

        // Враг уже мёртв (например, добит уроном от эффекта в прошлом ходу)
        if (health != null && health.IsDead)
        {
            EventBus.Publish(new EnemyTurnFinishedEvent { EnemyObject = gameObject });
            return;
        }

        // Урон от кровотечения / горения / яда в начале хода
        if (status != null) status.TickTurnStart();

        // Эффект мог добить врага
        if (health != null && health.IsDead)
        {
            EventBus.Publish(new EnemyTurnFinishedEvent { EnemyObject = gameObject });
            return;
        }

        // Заморозка: враг пропускает ход
        if (status != null && status.ConsumeFreeze())
        {
            Debug.Log((_stats != null ? _stats.EnemyName : gameObject.name) + " заморожен и пропускает ход.");
            EventBus.Publish(new EnemyTurnFinishedEvent { EnemyObject = gameObject });
            return;
        }

        // Замедление: -1 ОД на этот ход
        int actionPoints = _stats.maxActionPoints;
        if (status != null)
        {
            actionPoints = Mathf.Max(0, actionPoints - status.ConsumeSlowPenalty());
        }

        if (actionPoints <= 0)
        {
            EventBus.Publish(new EnemyTurnFinishedEvent { EnemyObject = gameObject });
            return;
        }

        // Находим игрока на сцене через класс GridController
        GridController playerInstance = FindFirstObjectByType<GridController>();
    
        if (playerInstance != null)
        {
            // Переводим мировые координаты игрока в координаты сетки
            Vector2Int playerGridPos = new Vector2Int(
                Mathf.RoundToInt(playerInstance.transform.position.x), 
                Mathf.RoundToInt(playerInstance.transform.position.z)
            );
        
            // Передаем координаты игрока в корутину движения и атаки врага
            StartCoroutine(EnemyTurnRoutine(playerGridPos, actionPoints));
        }
        else
        {
            // Если игрок на сцене не найден, просто завершаем ход этого врага
            EventBus.Publish(new EnemyTurnFinishedEvent { EnemyObject = gameObject });
        }
    }


    private IEnumerator EnemyTurnRoutine(Vector2Int playerGridPos, int actionPoints)
    {
        int apLeft = actionPoints;
        Health selfHealth = GetComponent<Health>();

        while (apLeft > 0)
        {
            // Если враг погиб, пока ждал своей очереди (например, от горения/яда) —
            // дальше не действуем, но ход обязательно завершаем.
            if (selfHealth != null && selfHealth.IsDead)
            {
                break;
            }

            // Игрок на соседней клетке (в т.ч. по диагонали) — атакуем, оставаясь на месте.
            // На клетку игрока враг не заходит: она не рассматривается как цель движения.
            if (IsAdjacentTo(playerGridPos))
            {
                AttackPlayer();
                apLeft--;
                yield return new WaitForSeconds(0.2f);
                continue;
            }

            Vector2Int nextStep = CalculateNextStepTowards(playerGridPos);

            // Идти некуда — враг остается на месте и завершает ход
            if (nextStep == _currentGridPos)
            {
                break;
            }

            _isMoving = true;
            ReservedSteps[this] = nextStep;

            Vector3 startPos = transform.position;
            Vector3 targetWorldPos = new Vector3((float)nextStep.x, 0.1f, (float)nextStep.y);
            float elapsed = 0f;
            float duration = 1f / moveSpeed;

            while (elapsed < duration)
            {
                transform.position = Vector3.Lerp(startPos, targetWorldPos, elapsed / duration);
                elapsed += Time.deltaTime;
                yield return null;
            }

            transform.position = targetWorldPos;
            // Страховка: удерживаем фишку горизонтально после каждого шага
            transform.rotation = Quaternion.Euler(90f, 0f, 0f); 
            _currentGridPos = nextStep;
            ReservedSteps.Remove(this);
            _isMoving = false;
            RefreshFogVisibility();

            apLeft--;
            yield return new WaitForSeconds(0.2f);
        }

        ReservedSteps.Remove(this);
        EventBus.Publish(new EnemyTurnFinishedEvent { EnemyObject = gameObject });
    }

    // Соседняя клетка по правилам движения врага (8 направлений, включая диагонали)
    private static bool AreAdjacent(Vector2Int a, Vector2Int b)
    {
        return Mathf.Max(Mathf.Abs(a.x - b.x), Mathf.Abs(a.y - b.y)) == 1;
    }

    private bool IsAdjacentTo(Vector2Int cell)
    {
        return AreAdjacent(_currentGridPos, cell);
    }

    private void AttackPlayer()
    {
        if (_stats == null) return;

        GridController playerInstance = FindFirstObjectByType<GridController>();
        if (playerInstance == null) return;

        Debug.Log(_stats.EnemyName + " " + LocalizationManager.Get("log_attack") + " " + _stats.damage + " " + LocalizationManager.Get("log_damage"));
        EventBus.Publish(new DamageEvent { Target = playerInstance.gameObject, Amount = _stats.damage });
    }

    // Ищет кратчайший путь по проходимым клеткам (BFS, 8 направлений) до клетки,
    // соседней с игроком, и возвращает первый шаг по этому пути.
    // Стены, вода, другие враги и клетка игрока считаются непроходимыми,
    // поэтому враг сам обходит препятствия, а не упирается в них.
    private Vector2Int CalculateNextStepTowards(Vector2Int playerPos)
    {
        if (_currentGridPos == playerPos) return _currentGridPos;

        Queue<Vector2Int> queue = new Queue<Vector2Int>();
        Dictionary<Vector2Int, Vector2Int> cameFrom = new Dictionary<Vector2Int, Vector2Int>();

        queue.Enqueue(_currentGridPos);
        cameFrom[_currentGridPos] = _currentGridPos;

        bool found = false;
        Vector2Int goal = _currentGridPos;

        while (queue.Count > 0 && !found)
        {
            Vector2Int current = queue.Dequeue();

            // Дошли до клетки, с которой можно атаковать игрока
            if (AreAdjacent(current, playerPos))
            {
                goal = current;
                found = true;
                break;
            }

            for (int i = 0; i < MoveDirections.Length; i++)
            {
                Vector2Int next = current + MoveDirections[i];

                // На клетку игрока враг не заходит — только атакует с соседней
                if (next == playerPos) continue;
                if (cameFrom.ContainsKey(next)) continue;
                if (!IsCellFreeForEnemy(next)) continue;

                cameFrom[next] = current;
                queue.Enqueue(next);
            }
        }

        if (!found) return _currentGridPos;

        // Восстанавливаем путь от цели обратно до старта и берём первый шаг
        Vector2Int step = goal;
        while (cameFrom[step] != _currentGridPos)
        {
            step = cameFrom[step];
        }
        return step;
    }

    // Проходимая клетка, на которой не стоит и на которую не шагает другой враг
    private bool IsCellFreeForEnemy(Vector2Int cell)
    {
        if (!GridGenerator.Instance.IsCellWalkable(cell)) return false;

        EnemyAI[] enemies = FindObjectsByType<EnemyAI>(FindObjectsInactive.Exclude);
        for (int i = 0; i < enemies.Length; i++)
        {
            EnemyAI other = enemies[i];
            if (other == null || other == this) continue;

            // Мёртвый враг (ещё не уничтоженный в конце кадра) клетку не занимает
            Health otherHealth = other.GetComponent<Health>();
            if (otherHealth != null && otherHealth.IsDead) continue;

            if (other.GridPosition == cell) return false;

            Vector2Int reserved;
            if (ReservedSteps.TryGetValue(other, out reserved) && reserved == cell) return false;
        }

        return true;
    }
}
