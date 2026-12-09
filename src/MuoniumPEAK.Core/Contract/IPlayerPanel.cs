namespace Muonium.Peak.Core.Contract
{
    /// <summary>The in-game music panel. Implemented by the Unity UI layer.</summary>
    public interface IPlayerPanel
    {
        bool IsOpen { get; }
        void Toggle();
        void Show();
        void Hide();
    }
}
