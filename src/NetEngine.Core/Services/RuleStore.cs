using NetEngine.Core.Models;

namespace NetEngine.Core.Services;

/// <summary>Thread-safe rule repository. Every mutation is normalized, saved to rules.json and announced.</summary>
public sealed class RuleStore
{
    private readonly ConfigStore _config;
    private readonly LogService _log;
    private readonly object _gate = new();
    private List<AppRule> _rules;

    public event Action? Changed;

    public RuleStore(ConfigStore config, LogService log)
    {
        _config = config;
        _log = log;
        _rules = config.LoadRules();
    }

    public IReadOnlyList<AppRule> Rules
    {
        get
        {
            lock (_gate)
            {
                return _rules.Select(r => r.Clone()).ToList();
            }
        }
    }

    public AppRule? Get(Guid id)
    {
        lock (_gate)
        {
            return _rules.FirstOrDefault(r => r.Id == id)?.Clone();
        }
    }

    public AppRule Add(AppRule rule)
    {
        rule = rule.Clone();
        rule.Normalize();
        EnsureValid(rule);
        lock (_gate)
        {
            _rules.Add(rule);
            SaveLocked();
        }

        _log.Info("rules", $"Добавлено правило «{rule.Name}» ({rule.ProcessNamesDisplay}).");
        Changed?.Invoke();
        return rule.Clone();
    }

    public AppRule Update(AppRule rule)
    {
        rule = rule.Clone();
        rule.Normalize();
        EnsureValid(rule);
        lock (_gate)
        {
            var index = _rules.FindIndex(r => r.Id == rule.Id);
            if (index < 0)
            {
                throw new InvalidOperationException("Правило не найдено.");
            }

            _rules[index] = rule;
            SaveLocked();
        }

        _log.Info("rules", $"Правило «{rule.Name}» сохранено.");
        Changed?.Invoke();
        return rule.Clone();
    }

    public bool Remove(Guid id)
    {
        AppRule? removed;
        lock (_gate)
        {
            removed = _rules.FirstOrDefault(r => r.Id == id);
            if (removed is null)
            {
                return false;
            }

            _rules.Remove(removed);
            SaveLocked();
        }

        _log.Info("rules", $"Правило «{removed.Name}» удалено.");
        Changed?.Invoke();
        return true;
    }

    public bool Move(Guid id, int delta)
    {
        lock (_gate)
        {
            var index = _rules.FindIndex(r => r.Id == id);
            var target = index + delta;
            if (index < 0 || target < 0 || target >= _rules.Count)
            {
                return false;
            }

            (_rules[index], _rules[target]) = (_rules[target], _rules[index]);
            SaveLocked();
        }

        Changed?.Invoke();
        return true;
    }

    public void ReplaceAll(IEnumerable<AppRule> rules)
    {
        var imported = rules
            .Where(r => r is not null)
            .Select(r =>
            {
                var copy = r.Clone();
                copy.Normalize();
                return copy;
            })
            .Where(r => r.Validate().Count == 0)
            .ToList();
        lock (_gate)
        {
            _rules = imported;
            SaveLocked();
        }

        _log.Info("rules", $"Импортировано правил: {imported.Count}.");
        Changed?.Invoke();
    }

    private static void EnsureValid(AppRule rule)
    {
        var errors = rule.Validate();
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors));
        }
    }

    private void SaveLocked() => _config.SaveRules(_rules);
}
