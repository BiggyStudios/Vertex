using System.Collections;
using System.Reflection;

namespace Vertex
{
    /// <summary>
    /// What <see cref="Component.Invoke(string, float)"/> and <see cref="Component.InvokeRepeating(string, float, float)"/>
    /// run: a coroutine that waits, calls the method, and perhaps waits and calls again. Left alone by StopAllCoroutines.
    /// </summary>
    internal sealed class InvokeRoutine(string name, Action call, float delay, float repeatEvery) : IEnumerator
    {
        private bool _waited;

        /// <summary>The method's name, or the delegate's, for <see cref="Component.CancelInvoke(string)"/>.</summary>
        public string Name { get; } = name;

        public object? Current { get; private set; }

        public bool MoveNext()
        {
            if (!_waited)
            {
                _waited = true;
                Current = new WaitForSeconds(Math.Max(0f, delay));
                return true;
            }

            call();
            if (repeatEvery <= 0f) return false;
            Current = new WaitForSeconds(repeatEvery);
            return true;
        }

        public void Reset() => throw new NotSupportedException();

        /// <summary>
        /// The method called <paramref name="name"/> on <paramref name="target"/> that takes nothing, public or not and
        /// declared on its class or one below it, as a delegate; or null if there's none.
        /// </summary>
        public static Action? Find(object target, string name)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (Type? type = target.GetType(); type != null && type != typeof(Component); type = type.BaseType)
            {
                if (type.GetMethod(name, flags, Type.EmptyTypes) is not { } method) continue;
                if (method.ReturnType == typeof(void)) return method.CreateDelegate<Action>(target);
                return () => method.Invoke(target, null);
            }

            return null;
        }
    }
}
