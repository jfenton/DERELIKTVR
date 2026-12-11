using System;
using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;

namespace DereliktVR
{
    // A game field seen through Il2CppInterop. The generated wrappers expose every Il2Cpp
    // field, private ones included, as a property of the same name; plain managed fields are
    // still fields. Either way callers get one accessor, like FieldInfo in the Mono build.
    sealed class MemberRef
    {
        readonly PropertyInfo _property;
        readonly FieldInfo _field;

        MemberRef(PropertyInfo property, FieldInfo field)
        {
            _property = property;
            _field = field;
        }

        public Type FieldType => _property != null ? _property.PropertyType : _field.FieldType;

        public object GetValue(object instance)
        {
            return _property != null ? _property.GetValue(instance, null) : _field.GetValue(instance);
        }

        public void SetValue(object instance, object value)
        {
            if (_property != null)
                _property.SetValue(instance, value, null);
            else
                _field.SetValue(instance, value);
        }

        internal static MemberRef Create(Type type, string name)
        {
            if (type == null)
                return null;
            PropertyInfo property = AccessTools.Property(type, name);
            if (property != null && property.GetIndexParameters().Length == 0)
                return new MemberRef(property, null);
            FieldInfo field = AccessTools.Field(type, name);
            return field != null ? new MemberRef(null, field) : null;
        }
    }

    static class Il2
    {
        static readonly System.Collections.Generic.Dictionary<string, Type> Types = new System.Collections.Generic.Dictionary<string, Type>();
        static int _scannedAssemblies;

        // AccessTools.TypeByName rescans every assembly on each call and logs a warning each
        // time it meets the interop CoreModule's two unloadable helper types. Index all types
        // once (and again only when new assemblies have loaded), skipping unloadable ones.
        public static Type FindType(string fullName)
        {
            lock (Types)
            {
                if (Types.TryGetValue(fullName, out Type found))
                    return found;

                Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
                if (assemblies.Length == _scannedAssemblies)
                    return null;
                _scannedAssemblies = assemblies.Length;
                foreach (Assembly assembly in assemblies)
                {
                    Type[] types;
                    try
                    {
                        types = assembly.GetTypes();
                    }
                    catch (ReflectionTypeLoadException partial)
                    {
                        types = partial.Types;
                    }
                    catch (Exception)
                    {
                        continue;
                    }

                    foreach (Type type in types)
                    {
                        if (type?.FullName != null && !Types.ContainsKey(type.FullName))
                            Types[type.FullName] = type;
                    }
                }

                return Types.TryGetValue(fullName, out found) ? found : null;
            }
        }

        public static MemberRef Field(Type type, string name)
        {
            return MemberRef.Create(type, name);
        }

        // Il2Cpp APIs taking a Type want Il2CppSystem.Type.
        public static Il2CppSystem.Type TypeOf(Type type)
        {
            return Il2CppType.From(type);
        }

        // Wrappers are typed by the API that returned them, not by the native object's class:
        // GetComponent(type) hands back a Component, and reflection on a WeaponsController
        // property then fails with "object does not match target type". Re-wrap the same
        // native object as the requested managed wrapper (they all take the IntPtr).
        public static object As(object value, Type type)
        {
            if (value == null || type == null || type.IsInstanceOfType(value))
                return value;
            if (value is Il2CppObjectBase native && native.Pointer != IntPtr.Zero)
                return Activator.CreateInstance(type, native.Pointer);
            return null;
        }

        // The wrapper for the object's actual Il2Cpp class, so GetType() and reflection see
        // e.g. PlayerMovementRegular rather than the declared PlayerMovement.
        public static object Actual(object value)
        {
            if (!(value is Il2CppObjectBase native) || native.Pointer == IntPtr.Zero)
                return value;
            Il2CppSystem.Type il2cppType = new Il2CppSystem.Object(native.Pointer).GetIl2CppType();
            Type managed = il2cppType != null ? Il2.FindType(il2cppType.FullName) : null;
            return managed != null && managed != value.GetType() && typeof(Il2CppObjectBase).IsAssignableFrom(managed)
                ? As(value, managed)
                : value;
        }

        // Il2Cpp class name of a wrapper, whatever wrapper type it came back as.
        public static string ClassName(object value)
        {
            if (value is Il2CppObjectBase native && native.Pointer != IntPtr.Zero)
            {
                Il2CppSystem.Type il2cppType = new Il2CppSystem.Object(native.Pointer).GetIl2CppType();
                if (il2cppType != null)
                    return il2cppType.Name;
            }

            return value?.GetType().Name;
        }
    }
}
