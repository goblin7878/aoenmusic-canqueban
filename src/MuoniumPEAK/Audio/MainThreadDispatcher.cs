using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Muonium.Peak.Audio
{
    /// <summary>
    /// Pumps queued delegates onto the Unity main thread. Unity objects (AudioSource, UnityWebRequest, AudioClip)
    /// may only be touched from there, so background work hands its result back through <see cref="Post"/> or
    /// <see cref="RunOnMainAsync(Action)"/>. The host object survives scene loads and is hidden from the hierarchy.
    /// </summary>
    internal sealed class MainThreadDispatcher : MonoBehaviour
    {
        private static MainThreadDispatcher _instance;
        private static int _mainThreadId;

        private readonly ConcurrentQueue<Action> _pending = new ConcurrentQueue<Action>();

        /// <summary>True on the Unity main thread.</summary>
        internal static bool IsMainThread
        {
            get { return _mainThreadId != 0 && Thread.CurrentThread.ManagedThreadId == _mainThreadId; }
        }

        /// <summary>
        /// Creates the hidden host object. Must run on the main thread: a worker thread has no
        /// <see cref="SynchronizationContext"/>, which is how a wrong-thread call is detected here.
        /// </summary>
        internal static MainThreadDispatcher Ensure()
        {
            if (_instance != null)
            {
                return _instance;
            }

            if (SynchronizationContext.Current == null)
            {
                throw new InvalidOperationException(
                    "The MuoniumPEAK audio backend must be created on the Unity main thread.");
            }

            GameObject host = new GameObject("MuoniumPEAK.MainThread");
            host.hideFlags = HideFlags.HideAndDontSave;
            if (Application.isPlaying)
            {
                UnityEngine.Object.DontDestroyOnLoad(host);
            }

            host.AddComponent<MainThreadDispatcher>();
            if (_instance == null)
            {
                throw new InvalidOperationException("MainThreadDispatcher host failed to initialize.");
            }

            return _instance;
        }

        /// <summary>Runs <paramref name="action"/> now on the main thread, or queues it for the next frame.</summary>
        internal static void Post(Action action)
        {
            if (action == null)
            {
                return;
            }

            if (IsMainThread)
            {
                action();
                return;
            }

            Ensure()._pending.Enqueue(action);
        }

        internal static Task RunOnMainAsync(Action action)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            return RunOnMainAsync(() =>
            {
                action();
                return true;
            });
        }

        internal static Task<T> RunOnMainAsync<T>(Func<T> func)
        {
            if (func == null)
            {
                throw new ArgumentNullException(nameof(func));
            }

            if (IsMainThread)
            {
                try
                {
                    return Task.FromResult(func());
                }
                catch (Exception e)
                {
                    return Task.FromException<T>(e);
                }
            }

            TaskCompletionSource<T> completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(() =>
            {
                try
                {
                    completion.TrySetResult(func());
                }
                catch (Exception e)
                {
                    completion.TrySetException(e);
                }
            });
            return completion.Task;
        }

        /// <summary>
        /// Starts a main-thread operation that itself is asynchronous (typically a coroutine wrapper) and hands
        /// back its completion. Separate from the <see cref="Func{T}"/> overload so neither call site is ambiguous.
        /// </summary>
        internal static Task<T> RunOnMainTaskAsync<T>(Func<Task<T>> func)
        {
            if (func == null)
            {
                throw new ArgumentNullException(nameof(func));
            }

            if (IsMainThread)
            {
                return func();
            }

            TaskCompletionSource<T> completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(() =>
            {
                Task<T> inner;
                try
                {
                    inner = func();
                }
                catch (Exception e)
                {
                    completion.TrySetException(e);
                    return;
                }

                if (inner == null)
                {
                    completion.TrySetResult(default(T));
                    return;
                }

                inner.ContinueWith(
                    completed =>
                    {
                        if (completed.IsFaulted)
                        {
                            completion.TrySetException(completed.Exception.InnerExceptions);
                        }
                        else if (completed.IsCanceled)
                        {
                            completion.TrySetCanceled();
                        }
                        else
                        {
                            completion.TrySetResult(completed.Result);
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            });
            return completion.Task;
        }

        /// <summary>Starts a coroutine on the hidden host object. Main thread only.</summary>
        internal static Coroutine RunCoroutine(IEnumerator routine)
        {
            if (routine == null)
            {
                throw new ArgumentNullException(nameof(routine));
            }

            return Ensure().StartCoroutine(routine);
        }

        /// <summary>Stops a coroutine started by <see cref="RunCoroutine"/>, which also unwinds its finally blocks.</summary>
        internal static void StopCoroutineOnMain(Coroutine coroutine)
        {
            if (coroutine == null || _instance == null)
            {
                return;
            }

            _instance.StopCoroutine(coroutine);
        }

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }

            _instance = this;
            if (_mainThreadId == 0)
            {
                _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            }
        }

        private void OnDestroy()
        {
            if (_instance == this)
            {
                _instance = null;
            }
        }

        private void Update()
        {
            Action action;
            while (_pending.TryDequeue(out action))
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    Debug.LogError("[MuoniumPEAK] main-thread callback failed: " + e);
                }
            }
        }
    }
}
