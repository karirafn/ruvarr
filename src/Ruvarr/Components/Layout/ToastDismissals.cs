namespace Ruvarr.Components.Layout;

// Scoped, so one instance lives per circuit: hidden toasts stay hidden across enhanced
// navigation and are forgotten on a full reload.
internal sealed class ToastDismissals
{
    private readonly HashSet<string> _hidden = [];

    public void Hide(string toastKey) => _hidden.Add(toastKey);

    public bool IsHidden(string toastKey) => _hidden.Contains(toastKey);
}
