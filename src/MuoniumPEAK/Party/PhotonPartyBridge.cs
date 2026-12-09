using System;
using System.Linq.Expressions;
using System.Reflection;

namespace Muonium.Peak.Party
{
    /// <summary>
    /// Reflection bridge onto PUN. The plugin assembly must not reference PhotonUnityNetworking /
    /// PhotonRealtime (MuoniumPEAK.csproj is out of bounds for this feature), so every Photon member
    /// is resolved from the already-loaded assemblies and cached once.
    ///
    /// Resolved from the real game binaries (PEAK_Data/Managed):
    ///   Photon.Pun.PhotonNetwork.InRoom                      : System.Boolean { get; }          (static)
    ///   Photon.Pun.PhotonNetwork.CurrentRoom                 : Photon.Realtime.Room { get; }   (static)
    ///   Photon.Pun.PhotonNetwork.OfflineMode                 : System.Boolean { get; set; }    (static)
    ///   Photon.Pun.PhotonNetwork.NetworkingClient            : Photon.Realtime.LoadBalancingClient (public static field)
    ///   Photon.Pun.PhotonNetwork.RaiseEvent(byte, object, Photon.Realtime.RaiseEventOptions, ExitGames.Client.Photon.SendOptions) : bool (static)
    ///   Photon.Realtime.RaiseEventOptions.Receivers         : Photon.Realtime.ReceiverGroup (public field; Others = 0, All = 1)
    ///   ExitGames.Client.Photon.SendOptions.SendReliable     : SendOptions (public static readonly field)
    ///   Photon.Realtime.LoadBalancingClient.EventReceived    : event Action&lt;ExitGames.Client.Photon.EventData&gt;
    ///   ExitGames.Client.Photon.EventData.Code               : System.Byte (public field)
    ///   ExitGames.Client.Photon.EventData.Sender             : System.Int32 { get; set; }
    ///   ExitGames.Client.Photon.EventData.CustomData         : System.Object { get; set; }
    ///   Photon.Realtime.Room.GetPlayer(int id, bool findMaster = false) : Photon.Realtime.Player
    ///   Photon.Realtime.Player.NickName                      : System.String { get; set; }
    /// </summary>
    internal sealed class PhotonPartyBridge
    {
        private const string PhotonNetworkFullName = "Photon.Pun.PhotonNetwork";

        private Type _raiseEventOptionsType;
        private FieldInfo _receiversField;
        private object _receiverOthers;

        private FieldInfo _sendReliableField;
        private object _sendReliable;

        private PropertyInfo _inRoomProperty;
        private PropertyInfo _offlineModeProperty;
        private PropertyInfo _currentRoomProperty;
        private PropertyInfo _localPlayerProperty;

        private FieldInfo _networkingClientField;

        private EventInfo _eventReceivedEvent;
        private Delegate _eventHandler;
        private MethodInfo _onEventMethod;
        private object _subscribedClient;

        private FieldInfo _eventCodeField;
        private PropertyInfo _eventCodeProperty;
        private PropertyInfo _eventSenderProperty;
        private PropertyInfo _eventCustomDataProperty;

        private MethodInfo _roomGetPlayer;
        private PropertyInfo _playerNickName;
        private PropertyInfo _playerCustomProperties;

        private const int FailureCooldownMs = 5000;

        private int _cooldownEndTick;

        private PhotonPartyBridge(MethodInfo raiseEvent)
        {
            _raiseEvent = raiseEvent;
        }

        private readonly MethodInfo _raiseEvent;

        /// <summary>
        /// Transient failures (PUN not initialised yet, a room switch mid-call) must not disable sync for
        /// good, but they must not throw once per frame either: after a failure every probe is skipped for
        /// a few seconds. Tick-based, wrap-safe for any interval below 24 days.
        /// </summary>
        private bool CoolingDown()
        {
            return unchecked(_cooldownEndTick - Environment.TickCount) > 0;
        }

        private void Cool()
        {
            _cooldownEndTick = unchecked(Environment.TickCount + FailureCooldownMs);
        }

        /// <summary>Raised for every custom event carrying our code. Arguments are (senderActorNumber, content).</summary>
        internal event Action<int, object> CustomEventReceived;

        internal static PhotonPartyBridge Create()
        {
            Type photonNetwork = FindLoadedType(PhotonNetworkFullName);
            if (photonNetwork == null)
            {
                return null;
            }

            MethodInfo raiseEvent = FindRaiseEvent(photonNetwork);
            if (raiseEvent == null)
            {
                return null;
            }

            PhotonPartyBridge bridge = new PhotonPartyBridge(raiseEvent);
            if (!bridge.Resolve(photonNetwork))
            {
                return null;
            }

            return bridge;
        }

        private static Type FindLoadedType(string fullName)
        {
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                try
                {
                    Type type = assemblies[i].GetType(fullName, false);
                    if (type != null)
                    {
                        return type;
                    }
                }
                catch (Exception)
                {
                }
            }

            return null;
        }

        private static MethodInfo FindRaiseEvent(Type photonNetwork)
        {
            MethodInfo[] methods = photonNetwork.GetMethods(BindingFlags.Public | BindingFlags.Static);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];
                if (method.Name != "RaiseEvent")
                {
                    continue;
                }

                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length == 4 && parameters[0].ParameterType == typeof(byte))
                {
                    return method;
                }
            }

            return null;
        }

        private bool Resolve(Type photonNetwork)
        {
            try
            {
                ParameterInfo[] raiseEventParameters = _raiseEvent.GetParameters();
                _raiseEventOptionsType = raiseEventParameters[2].ParameterType;
                Type sendOptionsType = raiseEventParameters[3].ParameterType;

                _receiversField = _raiseEventOptionsType.GetField("Receivers");
                if (_receiversField == null)
                {
                    return false;
                }

                _receiverOthers = Enum.Parse(_receiversField.FieldType, "Others");

                _sendReliableField = sendOptionsType.GetField("SendReliable", BindingFlags.Public | BindingFlags.Static);
                if (_sendReliableField == null)
                {
                    return false;
                }

                _sendReliable = _sendReliableField.GetValue(null);

                _inRoomProperty = photonNetwork.GetProperty("InRoom", BindingFlags.Public | BindingFlags.Static);
                _offlineModeProperty = photonNetwork.GetProperty("OfflineMode", BindingFlags.Public | BindingFlags.Static);
                _currentRoomProperty = photonNetwork.GetProperty("CurrentRoom", BindingFlags.Public | BindingFlags.Static);
                _localPlayerProperty = photonNetwork.GetProperty("LocalPlayer", BindingFlags.Public | BindingFlags.Static);
                if (_inRoomProperty == null || _offlineModeProperty == null || _currentRoomProperty == null)
                {
                    return false;
                }

                _networkingClientField = photonNetwork.GetField("NetworkingClient", BindingFlags.Public | BindingFlags.Static);
                if (_networkingClientField == null)
                {
                    return false;
                }

                Type loadBalancingClientType = _networkingClientField.FieldType;
                _eventReceivedEvent = loadBalancingClientType.GetEvent("EventReceived");
                if (_eventReceivedEvent == null)
                {
                    return false;
                }

                Type handlerType = _eventReceivedEvent.EventHandlerType;
                Type[] handlerArguments = handlerType.GetGenericArguments();
                if (handlerArguments.Length != 1)
                {
                    return false;
                }

                Type eventDataType = handlerArguments[0];
                _eventCodeField = eventDataType.GetField("Code");
                _eventCodeProperty = _eventCodeField == null ? eventDataType.GetProperty("Code") : null;
                _eventSenderProperty = eventDataType.GetProperty("Sender");
                _eventCustomDataProperty = eventDataType.GetProperty("CustomData");
                if (_eventCodeField == null && _eventCodeProperty == null)
                {
                    return false;
                }

                if (_eventSenderProperty == null || _eventCustomDataProperty == null)
                {
                    return false;
                }

                Type roomType = _currentRoomProperty.PropertyType;
                _roomGetPlayer = FindGetPlayer(roomType);
                Type playerType = _roomGetPlayer == null ? null : _roomGetPlayer.ReturnType;
                if (playerType != null)
                {
                    _playerNickName = playerType.GetProperty("NickName");
                    _playerCustomProperties = playerType.GetProperty("CustomProperties");
                }

                _onEventMethod = typeof(PhotonPartyBridge).GetMethod(
                    "OnPhotonEvent",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (_onEventMethod == null)
                {
                    return false;
                }

                ParameterExpression parameter = Expression.Parameter(eventDataType, "eventData");
                MethodCallExpression call = Expression.Call(
                    Expression.Constant(this),
                    _onEventMethod,
                    Expression.Convert(parameter, typeof(object)));
                _eventHandler = Expression.Lambda(handlerType, call, parameter).Compile();

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static MethodInfo FindGetPlayer(Type roomType)
        {
            MethodInfo[] methods = roomType.GetMethods(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo method = methods[i];
                if (method.Name != "GetPlayer")
                {
                    continue;
                }

                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.Length >= 1 && parameters[0].ParameterType == typeof(int))
                {
                    return method;
                }
            }

            return null;
        }

        /// <summary>True only inside a real (non-offline) Photon room.</summary>
        internal bool IsAvailable
        {
            get
            {
                if (CoolingDown())
                {
                    return false;
                }

                try
                {
                    if (!(bool)_inRoomProperty.GetValue(null, null))
                    {
                        return false;
                    }

                    if ((bool)_offlineModeProperty.GetValue(null, null))
                    {
                        return false;
                    }

                    return _currentRoomProperty.GetValue(null, null) != null;
                }
                catch (Exception)
                {
                    Cool();
                    return false;
                }
            }
        }

        internal bool Send(object content)
        {
            if (!IsAvailable)
            {
                return false;
            }

            try
            {
                object options = Activator.CreateInstance(_raiseEventOptionsType);
                _receiversField.SetValue(options, _receiverOthers);
                object[] arguments = new object[] { PartySyncService.EventCode, content, options, _sendReliable };
                object result = _raiseEvent.Invoke(null, arguments);
                return result is bool && (bool)result;
            }
            catch (Exception)
            {
                Cool();
                return false;
            }
        }

        /// <summary>Resolves the display name of an actor number, or null.</summary>
        internal string NameOf(int actorNumber)
        {
            if (CoolingDown() || _roomGetPlayer == null || _playerNickName == null)
            {
                return null;
            }

            try
            {
                object room = _currentRoomProperty.GetValue(null, null);
                if (room == null)
                {
                    return null;
                }

                object[] arguments = _roomGetPlayer.GetParameters().Length > 1
                    ? new object[] { actorNumber, false }
                    : new object[] { actorNumber };
                object player = _roomGetPlayer.Invoke(room, arguments);
                if (player == null)
                {
                    return null;
                }

                string nickname = _playerNickName.GetValue(player, null) as string;
                if (!string.IsNullOrEmpty(nickname))
                {
                    return nickname;
                }

                if (_playerCustomProperties != null)
                {
                    object table = _playerCustomProperties.GetValue(player, null);
                    if (table is System.Collections.Hashtable hashtable && hashtable.ContainsKey("nickName"))
                    {
                        return hashtable["nickName"] as string;
                    }
                }

                return null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal int LocalActorNumber
        {
            get
            {
                if (CoolingDown() || _localPlayerProperty == null)
                {
                    return 0;
                }

                try
                {
                    object player = _localPlayerProperty.GetValue(null, null);
                    if (player == null)
                    {
                        return 0;
                    }

                    PropertyInfo actorNumber = player.GetType().GetProperty("ActorNumber");
                    if (actorNumber == null)
                    {
                        return 0;
                    }

                    object value = actorNumber.GetValue(player, null);
                    return value is int ? (int)value : 0;
                }
                catch (Exception)
                {
                    return 0;
                }
            }
        }

        /// <summary>Subscribes once the networking client exists; safe to call repeatedly.</summary>
        internal bool TrySubscribe()
        {
            if (CoolingDown() || _eventHandler == null)
            {
                return false;
            }

            try
            {
                object client = _networkingClientField.GetValue(null);
                if (client == null)
                {
                    return false;
                }

                if (ReferenceEquals(client, _subscribedClient))
                {
                    return true;
                }

                if (_subscribedClient != null)
                {
                    _eventReceivedEvent.RemoveEventHandler(_subscribedClient, _eventHandler);
                    _subscribedClient = null;
                }

                _eventReceivedEvent.AddEventHandler(client, _eventHandler);
                _subscribedClient = client;
                return true;
            }
            catch (Exception)
            {
                Cool();
                return false;
            }
        }

        internal void Dispose()
        {
            if (_subscribedClient != null && _eventHandler != null)
            {
                try
                {
                    _eventReceivedEvent.RemoveEventHandler(_subscribedClient, _eventHandler);
                }
                catch (Exception)
                {
                }
            }

            _subscribedClient = null;
            _eventHandler = null;
            CustomEventReceived = null;
        }

        /// <summary>Called from PUN's own dispatch (main thread) for every received event.</summary>
        private void OnPhotonEvent(object eventData)
        {
            Action<int, object> handler = CustomEventReceived;
            if (handler == null || eventData == null)
            {
                return;
            }

            try
            {
                object code = _eventCodeField != null
                    ? _eventCodeField.GetValue(eventData)
                    : _eventCodeProperty.GetValue(eventData, null);
                if (!(code is byte) || (byte)code != PartySyncService.EventCode)
                {
                    return;
                }

                int sender = 0;
                object senderValue = _eventSenderProperty.GetValue(eventData, null);
                if (senderValue is int)
                {
                    sender = (int)senderValue;
                }

                object content = _eventCustomDataProperty.GetValue(eventData, null);
                handler(sender, content);
            }
            catch (Exception)
            {
                Cool();
            }
        }
    }
}
