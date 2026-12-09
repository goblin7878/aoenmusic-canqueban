using System;
using System.Reflection;
using UnityEngine;

namespace Muonium.Peak.WorldLyrics
{
    /// <summary>
    /// 反编译源码核实过的世界侧查询，全部只读：相机、本地角色、UI 层。
    /// 游戏类型一律走反射绑定（见 BindPlayer），不让 WorldLyrics 静态依赖 Assembly-CSharp 的成员：
    /// 游戏更新删字段时这里退化成「没有本地角色 → 整块隐藏」，而不是让 JIT 抛 TypeLoadException。
    /// </summary>
    internal static class WorldLyricsTarget
    {
        /// <summary>本地角色的一次快照；Present 为 false 时其余字段无意义。</summary>
        internal struct PlayerState
        {
            internal bool Present;
            internal bool Incapacitated;
            internal Vector3 Position;
        }

        private const string GameAssemblyName = "Assembly-CSharp";

        private static bool _playerBound;
        private static Assembly _gameAssembly;
        private static FieldInfo _localCharacterField;
        private static FieldInfo _dataField;
        private static FieldInfo _deadField;
        private static PropertyInfo _deadProperty;
        private static FieldInfo _passedOutField;
        private static FieldInfo _fullyPassedOutField;
        private static FieldInfo _mainCameraInstanceField;
        private static Type _mainCameraType;

        /// <summary>
        /// Camera.main 优先（反编译里 PointPing.cs:46、CameraQuad.cs:15、Mirror.cs:65 都用它，说明主相机带
        /// MainCamera 标签）；取不到再退回 MainCamera.instance 上的 Camera 组件。注意 MainCamera.cam
        /// （MainCamera.cs:8）是 internal 字段，插件程序集读不到，只能 GetComponent。
        /// </summary>
        internal static Camera ResolveCamera()
        {
            Camera cam = null;
            try
            {
                cam = Camera.main;
            }
            catch (Exception)
            {
                // Camera.main 在启动早期可能抛；继续走备用路径。
            }
            if (cam != null) return cam;

            try
            {
                BindPlayer();
                if (_mainCameraType == null || _mainCameraInstanceField == null) return null;
                object instance = _mainCameraInstanceField.GetValue(null);
                var component = instance as Component;
                if (component == null) return null; // 已销毁的 Unity 对象在这里等于 null
                return component.GetComponent<Camera>();
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 读 Character.localCharacter（Character.cs:123 的 public static 字段）与 CharacterData 的
        /// dead / passedOut / fullyPassedOut（CharacterData.cs:336 / 19 / 21）。
        /// 单人与联机都由 Character.Awake 赋值（Character.cs:334），所以两种模式同一路径；
        /// 加载画面/主菜单里没有本地角色，字段为 null → 上层隐藏。
        /// </summary>
        internal static PlayerState ReadLocalPlayer()
        {
            var state = new PlayerState();
            try
            {
                BindPlayer();
                if (_localCharacterField == null) return state;

                // 反射拿到的 object 不能直接用 != null：Unity 已销毁的对象引用非 null，必须转成
                // UnityEngine.Object 才走 Unity 重载的 ==（假 null）。
                var character = _localCharacterField.GetValue(null) as UnityEngine.Object;
                if (character == null) return state;

                var component = character as Component;
                if (component == null) return state;

                state.Present = true;
                state.Position = component.transform.position;

                if (_dataField != null)
                {
                    object data = _dataField.GetValue(character);
                    // dead 是属性（CharacterData.cs:336 的 get => _dead），passedOut / fullyPassedOut
                    // 是字段（CharacterData.cs:19 / :21）：两条绑定路径都要试。
                    state.Incapacitated = ReadBool(_deadField, data)
                        || ReadBool(_deadProperty, data)
                        || ReadBool(_passedOutField, data)
                        || ReadBool(_fullyPassedOutField, data);
                }
                return state;
            }
            catch (Exception)
            {
                return state; // 绑定失败等同于「没有本地角色」，上层安全隐藏
            }
        }

        /// <summary>
        /// 选一个相机确实在渲染的层：反编译里没有任何脚本设置主相机的 cullingMask（只有镜像相机
        /// MirrorCameraScript.cs:135/169 设过），所以默认掩码是全开的；这里仍按 cam.cullingMask 逐位确认，
        /// 免得真被裁剪时歌词静默消失。优先 "Ignore Raycast"（游戏不用它，见 HelperFunctions.cs:21-29 的
        /// 物理层集合），再退 "UI"，最后 Default。
        /// </summary>
        internal static int ResolveUiLayer(Camera cam)
        {
            int mask = cam != null ? cam.cullingMask : ~0;
            string[] candidates = { "Ignore Raycast", "UI", "Default" };
            for (int i = 0; i < candidates.Length; i++)
            {
                int layer = LayerMask.NameToLayer(candidates[i]);
                if (layer < 0) continue;
                if ((mask & (1 << layer)) != 0) return layer;
            }
            return 2; // Unity 内置 Ignore Raycast 的固定编号
        }

        private static bool ReadBool(FieldInfo field, object owner)
        {
            if (field == null || owner == null) return false;
            object value = field.GetValue(owner);
            return value is bool && (bool)value;
        }

        private static bool ReadBool(PropertyInfo property, object owner)
        {
            if (property == null || owner == null) return false;
            object value = property.GetValue(owner, null);
            return value is bool && (bool)value;
        }

        private static void BindPlayer()
        {
            if (_playerBound) return;

            // 程序集可能还没进 AppDomain（预加载阶段的插件调用）：这种情况不锁死，下一帧再试。
            if (_gameAssembly == null) _gameAssembly = FindGameAssembly();
            if (_gameAssembly == null) return;

            _playerBound = true;

            const BindingFlags staticPublic = BindingFlags.Public | BindingFlags.Static;
            const BindingFlags instancePublic = BindingFlags.Public | BindingFlags.Instance;

            Type character = _gameAssembly.GetType("Character", false);
            if (character != null)
            {
                _localCharacterField = character.GetField("localCharacter", staticPublic);
                _dataField = character.GetField("data", instancePublic);
            }

            Type data = _gameAssembly.GetType("CharacterData", false);
            if (data != null)
            {
                _deadField = data.GetField("dead", instancePublic);
                _deadProperty = data.GetProperty("dead", instancePublic);
                _passedOutField = data.GetField("passedOut", instancePublic);
                _fullyPassedOutField = data.GetField("fullyPassedOut", instancePublic);
            }

            _mainCameraType = _gameAssembly.GetType("MainCamera", false);
            if (_mainCameraType != null)
            {
                _mainCameraInstanceField = _mainCameraType.GetField("instance", staticPublic);
            }
        }

        private static Assembly FindGameAssembly()
        {
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                Assembly assembly = assemblies[i];
                try
                {
                    if (string.Equals(assembly.GetName().Name, GameAssemblyName, StringComparison.Ordinal))
                    {
                        return assembly;
                    }
                }
                catch (Exception)
                {
                    // 动态程序集可能取不到名字，跳过。
                }
            }
            return null;
        }
    }
}
