using BepInEx;
using BepInEx.Logging;

namespace Muonium.Peak
{
    [BepInPlugin(Guid, Name, Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.muonium.peakmusic";
        public const string Name = "MuoniumPlayer for PEAK";
        public const string Version = "0.1.0";

        internal static ManualLogSource Log;

        private Config _config;

        private void Awake()
        {
            Log = Logger;
            _config = new Config(this);
            App.Launch(this, _config);
            Log.LogInfo(Name + " " + Version + " loaded.");
        }

        private void Update()
        {
            App.Update();
        }

        private void OnDestroy()
        {
            App.Shutdown();
        }
    }
}
