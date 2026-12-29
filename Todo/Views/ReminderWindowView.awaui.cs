using AwAUI.UI;
using Todo.Localization;
using Todo.Services;

namespace Todo.Views;

public partial class ReminderWindowView : Component
{
    private readonly List<ReminderCardItem> _cards;
    private readonly Action<ReminderCardItem> _complete;
    private readonly Action<ReminderCardItem> _snooze;
    private readonly Action<ReminderCardItem> _dismiss;
    private readonly Action _close;

    internal ReminderWindowView(
        List<ReminderCardItem> cards,
        Action<ReminderCardItem> complete,
        Action<ReminderCardItem> snooze,
        Action<ReminderCardItem> dismiss,
        Action close)
    {
        PluginStyles.EnsureRegistered();
        _cards = cards;
        _complete = complete;
        _snooze = snooze;
        _dismiss = dismiss;
        _close = close;
    }

    private string CountText => _cards.Count > 0 ? string.Format(Strings.reminder_count.CurrentValue, _cards.Count) : string.Empty;

    internal void RefreshFromModel()
    {
        if (IsMounted) Invalidate();
    }

    protected override void OnUnmount()
    {
        base.OnUnmount();
    }

    private void OnCompleteClick(ReminderCardItem card, PointerEvent e) => _complete(card);
    private void OnSnoozeClick(ReminderCardItem card, PointerEvent e) => _snooze(card);
    private void OnDismissClick(ReminderCardItem card, PointerEvent e) => _dismiss(card);

    private void OnWindowKeyDown(KeyEvent e)
    {
        if (e.Key == "Escape")
        {
            e.PreventDefault();
            e.StopPropagation();
            _close();
        }
    }
}
