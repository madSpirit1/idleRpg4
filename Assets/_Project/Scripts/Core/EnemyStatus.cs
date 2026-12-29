using UnityEngine;

/// <summary>
/// Временные эффекты на враге: кровотечение/горение/яд (урон в начале хода),
/// замедление (-1 ОД) и заморозка (пропуск хода).
/// Вешается автоматически в EnemyAI.Awake и живёт до смерти врага.
/// </summary>
public class EnemyStatus : MonoBehaviour
{
    private int _dotDamage;
    private int _dotTurns;
    private string _dotType = "";
    private int _slowTurns;
    private int _freezeTurns;

    public bool HasDot => _dotTurns > 0 && _dotDamage > 0;
    public bool IsFrozen => _freezeTurns > 0;
    public bool IsSlowed => _slowTurns > 0;
    public string DotType => _dotType;

    public void ApplyDot(int damage, int turns, string type)
    {
        if (damage <= 0 || turns <= 0) return;

        _dotDamage = damage;
        _dotTurns = turns;
        _dotType = string.IsNullOrEmpty(type) ? "dot" : type;
    }

    public void ApplySlow(int turns)
    {
        if (turns > _slowTurns) _slowTurns = turns;
    }

    public void ApplyFreeze(int turns)
    {
        if (turns > _freezeTurns) _freezeTurns = turns;
    }

    public void RemoveDot(string type)
    {
        if (!HasDot) return;
        if (string.IsNullOrEmpty(type) || string.Equals(_dotType, type, System.StringComparison.OrdinalIgnoreCase))
        {
            _dotDamage = 0;
            _dotTurns = 0;
            _dotType = "";
        }
    }

    // Вызывается в начале хода врага: наносит урон от эффекта и уменьшает его длительность
    public void TickTurnStart()
    {
        if (!HasDot) return;

        int damage = _dotDamage;
        string type = _dotType;

        _dotTurns--;
        if (_dotTurns <= 0)
        {
            _dotDamage = 0;
            _dotType = "";
        }

        Debug.Log(LocalizedDotType(type) + " наносит " + gameObject.name + " " + damage + " урона.");
        EventBus.Publish(new DamageEvent { Target = gameObject, Amount = damage });
    }

    // true — враг пропускает этот ход
    public bool ConsumeFreeze()
    {
        if (_freezeTurns <= 0) return false;
        _freezeTurns--;
        return true;
    }

    // 1 — враг теряет 1 ОД в этот ход, 0 — без штрафа
    public int ConsumeSlowPenalty()
    {
        if (_slowTurns <= 0) return 0;
        _slowTurns--;
        return 1;
    }

    private static string LocalizedDotType(string type)
    {
        switch ((type ?? string.Empty).ToLowerInvariant())
        {
            case "bleed": return "Кровотечение";
            case "burn": return "Горение";
            case "poison": return "Яд";
            default: return "Эффект";
        }
    }
}
