using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace Muonium.Peak.UI
{
    /// <summary>
    /// Owns the EventSystem's Input System pointer actions while the panel is open.
    ///
    /// PEAK drives its own UI through InputSystem.actions.FindAction("UIConfirm"/...), so its
    /// InputSystemUIInputModule may have been configured with a subset of actions (or none of the
    /// pointer ones). A module with a partially filled action set skips the module's own
    /// AssignDefaultActions() path, because OnEnable only calls it when HasNoActions() is true:
    /// point/leftClick stay null and mouse clicks on uGUI never reach the panel.
    ///
    /// Acquire fills only the fields that are null or carry no binding, using an InputAction built
    /// here, and remembers every original value; Release writes those back. Assignments go through
    /// the module's own property setters (<c>point</c>, <c>leftClick</c>, ...) because those call the
    /// module's private SwapAction, which unhooks the old callbacks, hooks the new ones and routes
    /// enabling through the module's own reference counts.
    /// </summary>
    internal static class UiPointerInput
    {
        private const string ModuleTypeName = "UnityEngine.InputSystem.UI.InputSystemUIInputModule";
        private const string LegacyModuleTypeName = "UnityEngine.EventSystems.StandaloneInputModule";

        private const BindingFlags MemberFlags =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        private const string PointField = "m_PointAction";
        private const string LeftClickField = "m_LeftClickAction";
        private const string RightClickField = "m_RightClickAction";
        private const string MiddleClickField = "m_MiddleClickAction";
        private const string ScrollWheelField = "m_ScrollWheelAction";
        private const string MoveField = "m_MoveAction";
        private const string SubmitField = "m_SubmitAction";
        private const string CancelField = "m_CancelAction";

        /// <summary>Index-aligned with <see cref="ActionNames"/>.</summary>
        private static readonly string[] FieldNames =
        {
            PointField, LeftClickField, RightClickField, MiddleClickField,
            ScrollWheelField, MoveField, SubmitField, CancelField
        };

        /// <summary>Index-aligned public property names of the same module; index 0..5 are the ones we may fill.</summary>
        private static readonly string[] ActionNames =
        {
            "point", "leftClick", "rightClick", "middleClick", "scrollWheel", "move", "submit", "cancel"
        };

        /// <summary>Bindings substituted for actionNames[0..5] when PEAK's module has nothing usable.</summary>
        private static readonly string[][] RebuildBindings =
        {
            new[] { "<Mouse>/position" },
            new[] { "<Mouse>/leftButton" },
            new[] { "<Mouse>/rightButton" },
            new[] { "<Mouse>/middleButton" },
            new[] { "<Mouse>/scroll" },
            new[] { "<Gamepad>/leftStick", "<Gamepad>/dpad" }
        };

        /// <summary>Index-aligned with <see cref="RebuildBindings"/>; mirrors Unity's own default UI actions.</summary>
        private static readonly InputActionType[] RebuildTypes =
        {
            InputActionType.Value,
            InputActionType.PassThrough,
            InputActionType.PassThrough,
            InputActionType.PassThrough,
            InputActionType.PassThrough,
            InputActionType.PassThrough
        };

        /// <summary>Index-aligned with <see cref="RebuildBindings"/>.</summary>
        private static readonly string[] RebuildControlTypes =
        {
            "Vector2", "Button", "Button", "Button", "Vector2", "Vector2"
        };

        /// <summary>One filled (or newly enabled) action and the state needed to put it back.</summary>
        private sealed class Patch
        {
            public string Name;
            public BaseInputModule Module;
            public PropertyInfo Property;
            public FieldInfo Field;
            public InputActionReference Original;
            public bool OriginalEnabled;
            public bool WeEnabledOriginal;
            public InputAction OurAction;
            public InputActionReference OurReference;
        }

        private static readonly List<Patch> _patches = new List<Patch>();
        private static EventSystem _acquiredOn;
        private static bool _diagnosed;
        private static Component _moduleWeAdded;
        private static BaseInputModule _moduleWeEnabled;
        private static bool _weEnabledModule;
        private static bool _weEnabledEventSystem;

        // ---------------------------------------------------------------- diagnose

        /// <summary>
        /// Prints the state the click path depends on: the EventSystem and its module, the module's
        /// eight pointer actions, and two raycasts. Read-only; safe to call at any time.
        /// </summary>
        internal static void Diagnose(EventSystem es, Action<string> log)
        {
            try
            {
                if (es == null)
                {
                    es = EventSystem.current;
                }

                if (es == null)
                {
                    Report(log, "input: diagnose skipped, there is no EventSystem at all");
                    return;
                }

                BaseInputModule module = es.currentInputModule;
                Report(log, "input: diagnose EventSystem '" + es.gameObject.name
                            + "' activeInHierarchy=" + es.gameObject.activeInHierarchy
                            + " enabled=" + es.enabled
                            + " module=" + (module == null ? "<none>" : module.GetType().FullName));

                if (module == null)
                {
                    Report(log, "input: diagnose no input module attached, uGUI receives no pointer input at all");
                }
                else if (IsModuleOrDerived(module.GetType(), ModuleTypeName))
                {
                    for (int i = 0; i < ActionNames.Length; i++)
                    {
                        object reference = ReadReference(module.GetType(), module, FieldNames[i]);
                        Report(log, "input: diagnose " + ActionNames[i] + " field " + FieldNames[i] + " = " + DescribeReference(reference));
                    }

                    Report(log, "input: diagnose actionsAsset = " + DescribeAsset(module));
                }
                else
                {
                    Report(log, "input: diagnose module " + module.GetType().FullName
                                + " is not " + ModuleTypeName + ", none of its actions are inspected or filled");
                }

                RaycastProbe(es, "center", new Vector2(Screen.width * 0.5f, Screen.height * 0.5f), log);
                RaycastProbe(es, "pointer", PointerPosition(), log);
            }
            catch (Exception e)
            {
                Report(log, "input: diagnose failed " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static void RaycastProbe(EventSystem es, string label, Vector2 point, Action<string> log)
        {
            try
            {
                var data = new PointerEventData(es);
                data.position = point;
                var hits = new List<RaycastResult>();
                es.RaycastAll(data, hits);

                string top = "<none>";
                var names = new List<string>();
                for (int i = 0; i < hits.Count && i < 3; i++)
                {
                    RaycastResult hit = hits[i];
                    names.Add((hit.gameObject == null ? "<destroyed>" : hit.gameObject.name) + "/depth=" + hit.depth);
                }

                if (names.Count > 0)
                {
                    top = string.Join(", ", names.ToArray());
                }

                Report(log, "input: diagnose raycast " + label + " at (" + point.x.ToString("0") + "," + point.y.ToString("0")
                            + ") hits=" + hits.Count + " topmost=[" + top + "]");

                if (hits.Count == 0)
                {
                    Report(log, "input: diagnose 0 hits under " + label
                                + " means no raycast target sits there: with the window hidden this is expected, "
                                + "with it visible the canvas/GraphicRaycaster is not reachable");
                }
            }
            catch (Exception e)
            {
                Report(log, "input: diagnose raycast " + label + " failed " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static Vector2 PointerPosition()
        {
            try
            {
                Mouse mouse = Mouse.current;
                if (mouse != null)
                {
                    return mouse.position.ReadValue();
                }
            }
            catch
            {
                // A broken pointer device must not stop the diagnostic.
            }

            try
            {
                UnityEngine.InputSystem.Pointer pointer = UnityEngine.InputSystem.Pointer.current;
                if (pointer != null && pointer.position != null)
                {
                    return pointer.position.ReadValue();
                }
            }
            catch
            {
            }

            return new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        }

        private static string DescribeReference(object reference)
        {
            if (reference == null)
            {
                return "null";
            }

            var typed = reference as InputActionReference;
            if (typed == null)
            {
                return "unexpected reference type " + reference.GetType().FullName;
            }

            InputAction action = typed.action;
            if (action == null)
            {
                return "reference without action";
            }

            int bound = 0;
            var paths = new List<string>();
            var bindings = action.bindings;
            for (int i = 0; i < bindings.Count; i++)
            {
                if (string.IsNullOrEmpty(bindings[i].path))
                {
                    continue;
                }

                bound++;
                if (paths.Count < 6)
                {
                    paths.Add(bindings[i].path);
                }
            }

            return "action '" + (action.name ?? "?") + "' enabled=" + action.enabled
                   + " bindings=" + bindings.Count + " bound=" + bound
                   + " paths=[" + string.Join(", ", paths.ToArray()) + "]";
        }

        private static string DescribeAsset(object module)
        {
            try
            {
                PropertyInfo asset = FindProperty(module.GetType(), "actionsAsset");
                if (asset == null)
                {
                    return "<no actionsAsset property>";
                }

                object value = asset.GetValue(module, null);
                return value == null ? "null" : value.ToString();
            }
            catch (Exception e)
            {
                return "<unreadable: " + e.GetType().Name + ">";
            }
        }

        // ---------------------------------------------------------------- acquire

        /// <summary>
        /// Fills the pointer actions the module is missing. Idempotent: a second call on the same
        /// EventSystem only logs. Returns the number of fields this call touched.
        /// </summary>
        internal static int Acquire(EventSystem es, Action<string> log)
        {
            try
            {
                if (es == null)
                {
                    es = EventSystem.current;
                }

                if (es == null)
                {
                    Report(log, "input: acquire skipped, no EventSystem (EventSystemBootstrap.Ensure must run first)");
                    return 0;
                }

                if (_acquiredOn == es)
                {
                    Report(log, "input: acquire skipped, pointer actions are already held on '" + es.gameObject.name
                                + "' (" + _patches.Count + " field(s) touched)");
                    return 0;
                }

                if (!_diagnosed)
                {
                    _diagnosed = true;
                    Diagnose(es, log);
                }

                EnsureEventSystemEnabled(es, log);

                BaseInputModule module = es.currentInputModule;
                if (module == null)
                {
                    module = AddInputSystemModule(es, log);
                }

                if (module == null)
                {
                    Report(log, "input: acquire stopped, the EventSystem has no usable input module");
                    return 0;
                }

                Type moduleType = module.GetType();
                if (!IsModuleOrDerived(moduleType, ModuleTypeName))
                {
                    if (IsModuleOrDerived(moduleType, LegacyModuleTypeName))
                    {
                        Report(log, "input: acquire left " + moduleType.FullName
                                    + " untouched (legacy module, uses Input.mousePosition); no second module added");
                    }
                    else
                    {
                        Report(log, "input: acquire left unknown module " + moduleType.FullName
                                    + " untouched; degradation: the panel relies on whatever actions PEAK configured, "
                                    + "no field is filled and Release restores nothing");
                    }

                    return 0;
                }

                EnsureModuleEnabled(module, log);
                int touched = FillPointerActions(module, moduleType, log);
                _acquiredOn = es;
                Report(log, "input: acquire done, " + touched + " field(s) filled, "
                            + _patches.Count + " field(s) held for restore");
                return touched;
            }
            catch (Exception e)
            {
                Report(log, "input: acquire failed " + e.GetType().Name + ": " + e.Message);
                return 0;
            }
        }

        private static int FillPointerActions(BaseInputModule module, Type moduleType, Action<string> log)
        {
            int touched = 0;

            for (int i = 0; i < RebuildBindings.Length; i++)
            {
                string name = ActionNames[i];
                PropertyInfo property = FindProperty(moduleType, name);
                FieldInfo field = FindField(moduleType, FieldNames[i]);

                if (property == null && field == null)
                {
                    Report(log, "input: " + name + " skipped, neither property '" + name + "' nor field '"
                                + FieldNames[i] + "' exists on " + moduleType.FullName);
                    continue;
                }

                var original = ReadReference(moduleType, module, FieldNames[i]) as InputActionReference;
                InputAction originalAction = original == null ? null : original.action;
                bool originalEnabled = originalAction != null && originalAction.enabled;
                int bound = CountBoundPaths(originalAction);

                if (originalAction != null && bound > 0)
                {
                    if (originalEnabled)
                    {
                        Report(log, "input: " + name + " kept PEAK's action '" + (originalAction.name ?? "?")
                                    + "' (" + bound + " bound path(s), enabled)");
                        continue;
                    }

                    bool enabled = EnableThroughModule(module, original, log);
                    _patches.Add(new Patch
                    {
                        Name = name,
                        Module = module,
                        Property = property,
                        Field = field,
                        Original = original,
                        OriginalEnabled = false,
                        WeEnabledOriginal = enabled
                    });

                    if (enabled)
                    {
                        touched++;
                    }

                    Report(log, "input: " + name + " existed with " + bound + " bound path(s) but was disabled; "
                                + (enabled ? "enabled through the module (restored on Release)" : "could not be enabled"));
                    continue;
                }

                InputAction action = BuildAction(i, log);
                if (action == null)
                {
                    continue;
                }

                InputActionReference reference = InputActionReference.Create(action);
                bool written = WriteReference(module, property, field, name, reference, log);
                try
                {
                    action.Enable();
                }
                catch (Exception e)
                {
                    Report(log, "input: enabling our " + name + " action failed: " + e.GetType().Name + ": " + e.Message);
                }

                _patches.Add(new Patch
                {
                    Name = name,
                    Module = module,
                    Property = property,
                    Field = field,
                    Original = original,
                    OriginalEnabled = originalEnabled,
                    WeEnabledOriginal = false,
                    OurAction = action,
                    OurReference = reference
                });

                if (written)
                {
                    touched++;
                }

                Report(log, "input: " + name + " filled (was " + (original == null ? "null" : "bound=0")
                            + ") with bindings [" + string.Join(", ", BindingsOf(action)) + "] enabled=" + action.enabled);
            }

            return touched;
        }

        private static InputAction BuildAction(int index, Action<string> log)
        {
            string name = ActionNames[index];
            try
            {
                var action = new InputAction("MuoniumPanel." + name, RebuildTypes[index], null, null, null, RebuildControlTypes[index]);

                string[] paths = RebuildBindings[index];
                for (int i = 0; i < paths.Length; i++)
                {
                    action.AddBinding(paths[i], null, null, null);
                }

                if (index == 5)
                {
                    var composite = action.AddCompositeBinding("2DVector", null, null);
                    composite.With("Up", "<Keyboard>/upArrow", null, null);
                    composite.With("Down", "<Keyboard>/downArrow", null, null);
                    composite.With("Left", "<Keyboard>/leftArrow", null, null);
                    composite.With("Right", "<Keyboard>/rightArrow", null, null);
                }

                return action;
            }
            catch (Exception e)
            {
                Report(log, "input: building our '" + name + "' action failed: " + e.GetType().Name + ": " + e.Message);
                return null;
            }
        }

        private static string[] BindingsOf(InputAction action)
        {
            var paths = new List<string>();
            try
            {
                var bindings = action.bindings;
                for (int i = 0; i < bindings.Count; i++)
                {
                    string path = bindings[i].path;
                    if (!string.IsNullOrEmpty(path))
                    {
                        paths.Add(path);
                    }
                }
            }
            catch
            {
                // Reporting only; never break a fill because the log could not be built.
            }

            return paths.ToArray();
        }

        private static int CountBoundPaths(InputAction action)
        {
            if (action == null)
            {
                return 0;
            }

            try
            {
                int bound = 0;
                var bindings = action.bindings;
                for (int i = 0; i < bindings.Count; i++)
                {
                    if (!string.IsNullOrEmpty(bindings[i].path))
                    {
                        bound++;
                    }
                }

                return bound;
            }
            catch
            {
                return 0;
            }
        }

        // ---------------------------------------------------------------- release

        /// <summary>Puts every field this module had before Acquire back, and drops our own artifacts.</summary>
        internal static void Release(EventSystem es)
        {
            Release(es, null);
        }

        /// <inheritdoc cref="Release(EventSystem)"/>
        internal static void Release(EventSystem es, Action<string> log)
        {
            try
            {
                // Restore onto the instance we patched, not onto whatever the EventSystem carries now:
                // PEAK may have swapped its module in the meantime.
                EventSystem owner = es != null ? es : _acquiredOn;

                for (int i = _patches.Count - 1; i >= 0; i--)
                {
                    Patch patch = _patches[i];
                    BaseInputModule module = patch.Module;

                    bool restoredField = patch.OurReference != null;
                    if (module != null && restoredField)
                    {
                        bool restored = WriteReference(module, patch.Property, patch.Field, patch.Name, patch.Original, log);
                        Report(log, "input: " + patch.Name + " restored to "
                                    + (patch.Original == null ? "null" : "PEAK's original reference")
                                    + (restored ? "" : " (FAILED)"));
                    }

                    // SwapAction enables whatever reference it is given, so an original that was
                    // disabled before Acquire has to be disabled again after the restore.
                    bool disableOriginal = patch.Original != null && !patch.OriginalEnabled
                                           && (patch.WeEnabledOriginal || restoredField);
                    if (module != null && disableOriginal)
                    {
                        bool disabled = DisableThroughModule(module, patch.Original, log);
                        Report(log, "input: " + patch.Name + " disabled again (it was disabled before Acquire)=" + disabled);
                    }

                    if (patch.OurAction != null)
                    {
                        try
                        {
                            patch.OurAction.Disable();
                        }
                        catch
                        {
                        }

                        try
                        {
                            patch.OurAction.Dispose();
                        }
                        catch (Exception e)
                        {
                            Report(log, "input: disposing our " + patch.Name + " action failed: " + e.GetType().Name);
                        }
                    }

                    if (patch.OurReference != null)
                    {
                        try
                        {
                            UnityEngine.Object.Destroy(patch.OurReference);
                        }
                        catch (Exception e)
                        {
                            Report(log, "input: destroying our " + patch.Name + " reference failed: " + e.GetType().Name);
                        }
                    }
                }

                _patches.Clear();
                _diagnosed = false;

                if (_moduleWeAdded != null)
                {
                    try
                    {
                        UnityEngine.Object.Destroy(_moduleWeAdded);
                        Report(log, "input: removed the input module Acquire had to add");
                    }
                    catch (Exception e)
                    {
                        Report(log, "input: removing the added module failed: " + e.GetType().Name);
                    }

                    _moduleWeAdded = null;
                }

                BaseInputModule moduleWeEnabled = _moduleWeEnabled;
                if (_weEnabledModule && moduleWeEnabled != null)
                {
                    try
                    {
                        moduleWeEnabled.enabled = false;
                        Report(log, "input: input module disabled again (it was disabled before Acquire)");
                    }
                    catch
                    {
                    }
                }

                if (_weEnabledEventSystem && owner != null)
                {
                    try
                    {
                        owner.enabled = false;
                        Report(log, "input: EventSystem disabled again (it was disabled before Acquire)");
                    }
                    catch
                    {
                    }
                }

                _weEnabledEventSystem = false;
                _weEnabledModule = false;
                _moduleWeEnabled = null;
                _acquiredOn = null;
            }
            catch (Exception e)
            {
                Report(log, "input: release failed " + e.GetType().Name + ": " + e.Message);
            }
        }

        // ---------------------------------------------------------------- plumbing

        private static void EnsureEventSystemEnabled(EventSystem es, Action<string> log)
        {
            try
            {
                if (es.enabled && es.gameObject.activeInHierarchy)
                {
                    return;
                }

                if (!es.gameObject.activeInHierarchy)
                {
                    Report(log, "input: EventSystem '" + es.gameObject.name
                                + "' sits on an inactive GameObject; enabling it is out of our reach");
                    return;
                }

                es.enabled = true;
                _weEnabledEventSystem = es.enabled;
                Report(log, "input: EventSystem '" + es.gameObject.name + "' was disabled, enabled it (reverted on Release)");
            }
            catch (Exception e)
            {
                Report(log, "input: enabling the EventSystem failed " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static void EnsureModuleEnabled(BaseInputModule module, Action<string> log)
        {
            try
            {
                if (module.enabled)
                {
                    return;
                }

                module.enabled = true;
                _weEnabledModule = module.enabled;
                _moduleWeEnabled = module;
                Report(log, "input: input module " + module.GetType().Name + " was disabled, enabled it (reverted on Release)");
            }
            catch (Exception e)
            {
                Report(log, "input: enabling the input module failed " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static BaseInputModule AddInputSystemModule(EventSystem es, Action<string> log)
        {
            try
            {
                Type type = ResolveType(ModuleTypeName);
                if (type == null)
                {
                    Report(log, "input: " + ModuleTypeName + " is not loaded, cannot add a module");
                    return null;
                }

                if (!es.gameObject.activeInHierarchy)
                {
                    Report(log, "input: EventSystem GameObject is inactive, an added module would stay disabled");
                }

                Component added = es.gameObject.AddComponent(type);
                _moduleWeAdded = added;
                Report(log, "input: EventSystem had no input module, added " + type.FullName
                            + " (its own defaults are used, and it is removed on Release)");
                return added as BaseInputModule;
            }
            catch (Exception e)
            {
                Report(log, "input: adding " + ModuleTypeName + " failed " + e.GetType().Name + ": " + e.Message);
                return null;
            }
        }

        private static bool WriteReference(object module, PropertyInfo property, FieldInfo field, string name,
                                          InputActionReference value, Action<string> log)
        {
            if (property != null && property.CanWrite)
            {
                try
                {
                    property.SetValue(module, value, null);
                    return true;
                }
                catch (Exception e)
                {
                    Report(log, "input: setting property '" + name + "' threw " + e.GetType().Name + ": " + e.Message
                                + ", falling back to the backing field");
                }
            }

            if (field == null)
            {
                Report(log, "input: no writable property or field for '" + name + "'");
                return false;
            }

            try
            {
                field.SetValue(module, value);
                if (!Rehook(module, log))
                {
                    Report(log, "input: wrote field '" + field.Name + "' but could not re-hook the callbacks; "
                                + "the action may not be read until the module is re-enabled");
                }

                return true;
            }
            catch (Exception e)
            {
                Report(log, "input: writing field '" + field.Name + "' failed " + e.GetType().Name + ": " + e.Message);
                return false;
            }
        }

        private static bool Rehook(object module, Action<string> log)
        {
            try
            {
                MethodInfo unhook = FindMethod(module.GetType(), "UnhookActions");
                MethodInfo hook = FindMethod(module.GetType(), "HookActions");
                if (unhook == null || hook == null)
                {
                    return false;
                }

                unhook.Invoke(module, null);
                hook.Invoke(module, null);
                return true;
            }
            catch (Exception e)
            {
                Report(log, "input: re-hook threw " + e.GetType().Name + ": " + e.Message);
                return false;
            }
        }

        private static bool EnableThroughModule(BaseInputModule module, InputActionReference reference, Action<string> log)
        {
            try
            {
                MethodInfo method = FindMethod(module.GetType(), "EnableInputAction");
                if (method != null)
                {
                    method.Invoke(module, new object[] { reference });
                    return true;
                }
            }
            catch (Exception e)
            {
                Report(log, "input: EnableInputAction threw " + e.GetType().Name + ": " + e.Message + ", enabling directly");
            }

            try
            {
                if (reference != null && reference.action != null)
                {
                    reference.action.Enable();
                    return reference.action.enabled;
                }
            }
            catch (Exception e)
            {
                Report(log, "input: enabling the action directly threw " + e.GetType().Name + ": " + e.Message);
            }

            return false;
        }

        private static bool DisableThroughModule(BaseInputModule module, InputActionReference reference, Action<string> log)
        {
            try
            {
                MethodInfo method = FindMethod(module.GetType(), "TryDisableInputAction");
                if (method != null)
                {
                    method.Invoke(module, new object[] { reference, false });
                    return true;
                }
            }
            catch (Exception e)
            {
                Report(log, "input: TryDisableInputAction threw " + e.GetType().Name + ": " + e.Message + ", disabling directly");
            }

            try
            {
                if (reference != null && reference.action != null)
                {
                    reference.action.Disable();
                    return true;
                }
            }
            catch (Exception e)
            {
                Report(log, "input: disabling the action directly threw " + e.GetType().Name + ": " + e.Message);
            }

            return false;
        }

        private static object ReadReference(Type moduleType, object module, string fieldName)
        {
            try
            {
                FieldInfo field = FindField(moduleType, fieldName);
                return field == null ? null : field.GetValue(module);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static FieldInfo FindField(Type type, string name)
        {
            for (Type walk = type; walk != null; walk = walk.BaseType)
            {
                try
                {
                    FieldInfo field = walk.GetField(name, MemberFlags);
                    if (field != null)
                    {
                        return field;
                    }
                }
                catch
                {
                }
            }

            return null;
        }

        private static PropertyInfo FindProperty(Type type, string name)
        {
            for (Type walk = type; walk != null; walk = walk.BaseType)
            {
                try
                {
                    PropertyInfo property = walk.GetProperty(name, MemberFlags);
                    if (property != null)
                    {
                        return property;
                    }
                }
                catch
                {
                }
            }

            return null;
        }

        private static MethodInfo FindMethod(Type type, string name)
        {
            for (Type walk = type; walk != null; walk = walk.BaseType)
            {
                try
                {
                    MethodInfo[] methods = walk.GetMethods(MemberFlags);
                    for (int i = 0; i < methods.Length; i++)
                    {
                        if (methods[i].Name == name)
                        {
                            return methods[i];
                        }
                    }
                }
                catch
                {
                }
            }

            return null;
        }

        private static bool IsModuleOrDerived(Type type, string fullName)
        {
            for (Type walk = type; walk != null; walk = walk.BaseType)
            {
                if (walk.FullName == fullName)
                {
                    return true;
                }
            }

            return false;
        }

        private static Type ResolveType(string fullName)
        {
            try
            {
                Type direct = Type.GetType(fullName + ", Unity.InputSystem", false);
                if (direct != null)
                {
                    return direct;
                }
            }
            catch
            {
            }

            try
            {
                var assemblies = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < assemblies.Length; i++)
                {
                    try
                    {
                        Type found = assemblies[i].GetType(fullName, false);
                        if (found != null)
                        {
                            return found;
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }

            return null;
        }

        private static void Report(Action<string> log, string message)
        {
            try
            {
                if (log != null)
                {
                    log(message);
                }
            }
            catch
            {
                // Never let logging break input setup.
            }
        }
    }
}
