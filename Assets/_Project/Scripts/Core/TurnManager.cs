using UnityEngine;
using System.Collections.Generic;

public class TurnManager : MonoBehaviour
{
    public static TurnManager Instance { get; private set; }

    public enum TurnPhase { Player, Enemies }
    
    [Header("Current Phase")]
    public TurnPhase currentPhase = TurnPhase.Player;

    // Список врагов, которые ещё не отходили в текущей фазе врагов
    private List<GameObject> _activeEnemies = new List<GameObject>();

    // Запущен ли сейчас ход игрока (защита от повторного запуска/завершения)
    private bool _playerTurnActive = false;

    private void Awake()
    {
        if (Instance == null) Instance = this;
        else Destroy(gameObject);
    }

    private void OnEnable()
    {
        // Ждём завершения хода врагов
        EventBus.Subscribe<EnemyTurnFinishedEvent>(OnEnemyFinishedTurn);
    }

    private void OnDisable()
    {
        EventBus.Unsubscribe<EnemyTurnFinishedEvent>(OnEnemyFinishedTurn);
    }

    private void Start()
    {
        StartPlayerTurn();
    }

    public void StartPlayerTurn()
    {
        // Защита: не запускаем ход игрока дважды подряд
        if (_playerTurnActive) return;

        _playerTurnActive = true;
        currentPhase = TurnPhase.Player;
        _activeEnemies.Clear();
        Debug.Log("--- НАЧАЛО ХОДА ИГРОКА ---");
        EventBus.Publish(new PlayerTurnStartedEvent());
    }

    public void EndPlayerTurn()
    {
        // Защита от повторного завершения хода (например, если скил и конец хода
        // сработали в одном кадре)
        if (!_playerTurnActive) return;

        _playerTurnActive = false;
        currentPhase = TurnPhase.Enemies;
        Debug.Log("--- ХОД ИГРОКА ЗАВЕРШЕН. ХОДЯТ ВРАГИ ---");

        // Находим всех живых врагов на сцене.
        // Важно: мёртвых (и тех, кто уже помечен на уничтожение в этом кадре,
        // например убит последним ударом, обнулившим ОД) в список НЕ добавляем,
        // иначе их ход никогда не завершится и игра зависнет в фазе врагов.
        EnemyAI[] allEnemies = FindObjectsByType<EnemyAI>(FindObjectsSortMode.None);
        _activeEnemies.Clear();

        for (int i = 0; i < allEnemies.Length; i++)
        {
            EnemyAI enemy = allEnemies[i];
            if (enemy == null || !enemy.isActiveAndEnabled) continue;

            Health health = enemy.GetComponent<Health>();
            if (health != null && health.IsDead) continue;

            _activeEnemies.Add(enemy.gameObject);
        }

        // Если живых врагов на карте нет — сразу возвращаем ход игроку
        if (_activeEnemies.Count == 0)
        {
            Debug.Log("Врагов на карте нет. Ход сразу возвращается игроку.");
            StartPlayerTurn();
            return;
        }

        // Публикуем событие начала хода врагов в шину
        EventBus.Publish(new EnemyTurnStartedEvent());
    }

    private void OnEnemyFinishedTurn(EnemyTurnFinishedEvent data)
    {
        if (currentPhase != TurnPhase.Enemies) return;

        // Убираем отходившего врага из списка ожидания
        if (data.EnemyObject != null)
        {
            _activeEnemies.Remove(data.EnemyObject);
        }

        // Если список пуст — значит ВСЕ враги сделали свои шаги
        if (_activeEnemies.Count == 0)
        {
            Debug.Log("Все враги отходили. Передаем ход игроку.");
            StartPlayerTurn();
        }
    }

    // Страховка от зависания фазы врагов: если в списке ожидания остались
    // только убитые/уничтоженные враги, сразу возвращаем ход игроку.
    private void Update()
    {
        if (currentPhase != TurnPhase.Enemies) return;

        for (int i = _activeEnemies.Count - 1; i >= 0; i--)
        {
            GameObject enemyObject = _activeEnemies[i];
            if (enemyObject == null)
            {
                _activeEnemies.RemoveAt(i);
                continue;
            }

            EnemyAI enemyAI = enemyObject.GetComponent<EnemyAI>();
            if (enemyAI == null || !enemyAI.isActiveAndEnabled)
            {
                _activeEnemies.RemoveAt(i);
                continue;
            }

            Health health = enemyObject.GetComponent<Health>();
            if (health != null && health.IsDead)
            {
                _activeEnemies.RemoveAt(i);
            }
        }

        if (_activeEnemies.Count == 0)
        {
            Debug.Log("Все враги погибли/пропали. Передаем ход игроку.");
            StartPlayerTurn();
        }
    }
}
