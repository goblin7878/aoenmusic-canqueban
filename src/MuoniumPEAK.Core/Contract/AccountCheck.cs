namespace Muonium.Peak.Core.Contract
{
    /// <summary>Result of asking the source who the current credential belongs to.</summary>
    public sealed class AccountCheck
    {
        public bool LoggedIn;
        public long UserId;
        public string Nickname;
        /// <summary>Human-readable outcome, always set (success text or the reason it failed).</summary>
        public string Message;
    }
}
