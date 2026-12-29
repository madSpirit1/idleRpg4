using UnityEngine;
using System.Collections;

public class EnemyAI : MonoBehaviour
{
    [Header("JSON Settings")]
    public string enemyTypeID = "bandit"; // Перезапишется спавнером при создании кодом
    public float moveSpeed = 4f;

    private EnemyStats _stats;
    private Vector2Int _currentGridPos;
    private bool _isMoving = false;
    private SpriteRenderer _spriteRenderer;

    // Логическая клетка врага (не мировая позиция — она меняется во время шага)
    public Vector2Int GridPosition => _currentGridPos;

    private void Awake()
    {
        // Ищем отрисовщик спрайтов на фишке или в ее дочерних объектах
        _spriteRenderer = GetComponentInChildren<SpriteRenderer>();

        // Контейнер временных эффектов (кровотечение, яд, замедление, заморозка)
        if (GetComponent<EnemyStatus>() == null)
        {
            gameObject.AddComponent<EnemyStatus>();
        }
    }

    private void OnEnable()
    {
        EventBus.Subscribe<EnemyTurnStartedEvent>(OnEnemyTurnStarted);
    }

    private void OnDisable()
    {
        // Важно: убитый враг уничтожается, и без отписки его обработчик
        // остался бы в EventBus и ломал бы следующие ходы врагов.
        EventBus.Unsubscribe<EnemyTurnStartedEvent>(OnEnemyTurnStarted);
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
    }

    // Ставит врага на конкретную клетку сразу после Instantiate (Start еще не успел выполниться).
    // Нужно, чтобы позиция была корректной для проверок занятости и для консоли.
    public void PlaceOnCell(Vector2Int cell)
    {
        _currentGridPos = cell;
        transform.position = new Vector3((float)cell.x, 0.1f, (float)cell.y);
        transform.rotation = Quaternion.Euler(90f, 0f, 0f);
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

        while (apLeft > 0)
        {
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
            _isMoving = false;

            apLeft--;
            yield return new WaitForSeconds(0.2f);
        }

        EventBus.Publish(new EnemyTurnFinishedEvent { EnemyObject = gameObject });
    }

    // Соседняя клетка по правилам движения врага (8 направлений, включая диагонали)
    private bool IsAdjacentTo(Vector2Int cell)
    {
        int distX = Mathf.Abs(cell.x - _currentGridPos.x);
        int distY = Mathf.Abs(cell.y - _currentGridPos.y);
        return Mathf.Max(distX, distY) == 1;
    }

    private void AttackPlayer()
    {
        if (_stats == null) return;

        GridController playerInstance = FindFirstObjectByType<GridController>();
        if (playerInstance == null) return;

        Debug.Log(_stats.EnemyName + " " + LocalizationManager.Get("log_attack") + " " + _stats.damage + " " + LocalizationManager.Get("log_damage"));
        EventBus.Publish(new DamageEvent { Target = playerInstance.gameObject, Amount = _stats.damage });
    }

    private Vector2Int CalculateNextStepTowards(Vector2Int playerPos)
    {
        int stepX = 0;
        if (playerPos.x > _currentGridPos.x) stepX = 1;
        else if (playerPos.x < _currentGridPos.x) stepX = -1;

        int stepY = 0;
        if (playerPos.y > _currentGridPos.y) stepY = 1;
        else if (playerPos.y < _currentGridPos.y) stepY = -1;

        Vector2Int targetStep = _currentGridPos + new Vector2Int(stepX, stepY);

        // Клетка игрока запрещена для шага: рядом с игроком враг только атакует
        if (targetStep != playerPos && IsCellFreeForEnemy(targetStep)) return targetStep;

        Vector2Int altX = _currentGridPos + new Vector2Int(stepX, 0);
        if (altX != _currentGridPos && altX != playerPos && IsCellFreeForEnemy(altX)) return altX;

        Vector2Int altY = _currentGridPos + new Vector2Int(0, stepY);
        if (altY != _currentGridPos && altY != playerPos && IsCellFreeForEnemy(altY)) return altY;

        return _currentGridPos;
    }

    // Проходимая клетка, на которой не стоит другой враг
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
        }

        return true;
    }
}
