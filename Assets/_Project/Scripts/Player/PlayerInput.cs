using UnityEngine;
using UnityEngine.InputSystem;

public class PlayerInput : MonoBehaviour
{
    private Camera _mainCamera;

    void Start()
    {
        _mainCamera = Camera.main;
    }

    void Update()
    {
        // Пока открыта консоль, игровой ввод не обрабатываем:
        // иначе пробел завершит ход, а клик по миру отправит персонажа в путь
        if (DebugConsole.IsOpen) return;

        Keyboard keyboard = Keyboard.current;
        if (keyboard == null) return;

        // --- СОХРАНЕНИЕ НА F5 ---
        if (keyboard.f5Key.wasPressedThisFrame)
        {
            GridGenerator.Instance.SaveGrid();
        }

        // --- ЗАГРУЗКА НА F6 ---
        if (keyboard.f6Key.wasPressedThisFrame)
        {
            GridGenerator.Instance.LoadGrid();
        }

        bool targeting = SkillController.Instance != null && SkillController.Instance.IsTargeting;

        // Esc отменяет прицеливание скилом
        if (targeting && keyboard.escapeKey.wasPressedThisFrame)
        {
            EventBus.Publish(new SkillCancelRequestEvent());
            return;
        }

        // --- ПРОПУСК ХОДА НА ПРОБЕЛ ---
        if (keyboard.spaceKey.wasPressedThisFrame)
        {
            if (targeting) EventBus.Publish(new SkillCancelRequestEvent());
            Debug.Log("Нажат Пробел. Запрос на ручное завершение хода...");
            EventBus.Publish(new PlayerEndTurnRequestEvent());
        }

        Mouse mouse = Mouse.current;
        if (mouse == null) return;

        // ПКМ отменяет прицеливание скилом
        if (targeting && mouse.rightButton.wasPressedThisFrame)
        {
            EventBus.Publish(new SkillCancelRequestEvent());
            return;
        }

        if (mouse.leftButton.wasPressedThisFrame)
        {
            // Клик по панели скилов не должен отправлять персонажа в путь
            if (SkillPanel.IsPointerOverUI()) return;

            if (_mainCamera == null) _mainCamera = Camera.main;

            if (!SkillController.TryGetCellUnderPointer(_mainCamera, out Vector2Int clickedCell)) return;

            // В режиме прицеливания клик применяет скил по клетке, а не идёт в неё
            if (targeting)
            {
                EventBus.Publish(new SkillCastRequestEvent { TargetGridPos = clickedCell });
                return;
            }

            // Отправляем запрос на построение пути к этой клетке
            EventBus.Publish(new PathRequestEvent { TargetGridPos = clickedCell });
        }
    }
}
