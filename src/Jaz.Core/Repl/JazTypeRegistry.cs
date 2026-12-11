using System.Text.Json.Nodes;

namespace Jaz;

public static class JazTypeRegistry
{
    private static readonly Lock DefaultsSync = new();
    private static bool _defaultsInitialized;

    public static JazTypeDescriptor<object?> Object => Get<object?>();

    public static JazTypeDescriptor<string> String => Get<string>();

    public static JazTypeDescriptor<bool> Bool => Get<bool>();

    public static JazTypeDescriptor<int> Int32 => Get<int>();

    public static JazTypeDescriptor<long> Int64 => Get<long>();

    public static JazTypeDescriptor<double> Double => Get<double>();

    public static JazTypeDescriptor<decimal> Decimal => Get<decimal>();

    public static JazTypeDescriptor<IReadOnlyList<object?>> ObjectList => Get<IReadOnlyList<object?>>();

    public static JazTypeDescriptor<IReadOnlyDictionary<string, object?>> ObjectDictionary =>
        Get<IReadOnlyDictionary<string, object?>>();

    public static JazTypeDescriptor<JsonNode> JsonNode => Get<JsonNode>();

    public static JazTypeDescriptor<T> Get<T>()
    {
        InitializeDefaults();
        return DescriptorSlot<T>.GetRequired();
    }

    public static bool TryGet<T>(out JazTypeDescriptor<T>? descriptor)
    {
        InitializeDefaults();
        return DescriptorSlot<T>.TryGet(out descriptor);
    }

    public static void Register<T>(JazTypeDescriptor<T> descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        InitializeDefaults();
        DescriptorSlot<T>.Set(descriptor);
    }

    public static bool TryRegister<T>(JazTypeDescriptor<T> descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        InitializeDefaults();
        return DescriptorSlot<T>.TrySet(descriptor);
    }

    private static void InitializeDefaults()
    {
        lock (DefaultsSync)
        {
            if (_defaultsInitialized)
            {
                return;
            }

            DescriptorSlot<object?>.SetInitial(new JazTypeDescriptor<object?>("object", "Any value, including null.", static _ => true, static value => value));
            DescriptorSlot<string>.SetInitial(new JazTypeDescriptor<string>("string", "A sequence of characters."));
            DescriptorSlot<bool>.SetInitial(new JazTypeDescriptor<bool>("bool", "The Boolean value true or false."));
            DescriptorSlot<int>.SetInitial(new JazTypeDescriptor<int>("int", "A 32-bit integer."));
            DescriptorSlot<long>.SetInitial(new JazTypeDescriptor<long>("long", "A 64-bit integer."));
            DescriptorSlot<double>.SetInitial(new JazTypeDescriptor<double>("double", "A double-precision floating-point number."));
            DescriptorSlot<decimal>.SetInitial(new JazTypeDescriptor<decimal>("decimal", "A decimal number."));
            DescriptorSlot<IReadOnlyList<object?>>.SetInitial(new JazTypeDescriptor<IReadOnlyList<object?>>("IReadOnlyList<object?>", "An ordered, read-only list of values."));
            DescriptorSlot<IReadOnlyDictionary<string, object?>>.SetInitial(new JazTypeDescriptor<IReadOnlyDictionary<string, object?>>("IReadOnlyDictionary<string, object?>", "A read-only map from string names to values."));
            DescriptorSlot<JsonNode>.SetInitial(new JazTypeDescriptor<JsonNode>("JsonNode", "A JSON object, array, scalar, or null node."));
            _defaultsInitialized = true;
        }
    }

    private static class DescriptorSlot<T>
    {
        private static readonly Lock Sync = new();
        private static JazTypeDescriptor<T>? _descriptor;

        public static void Set(JazTypeDescriptor<T> descriptor)
        {
            lock (Sync)
            {
                _descriptor = descriptor;
            }
        }

        public static void SetInitial(JazTypeDescriptor<T> descriptor)
        {
            lock (Sync)
            {
                _descriptor ??= descriptor;
            }
        }

        public static bool TrySet(JazTypeDescriptor<T> descriptor)
        {
            lock (Sync)
            {
                if (_descriptor is not null)
                {
                    return false;
                }

                _descriptor = descriptor;
                return true;
            }
        }

        public static bool TryGet(out JazTypeDescriptor<T>? descriptor)
        {
            lock (Sync)
            {
                descriptor = _descriptor;
                return descriptor is not null;
            }
        }

        public static JazTypeDescriptor<T> GetRequired()
        {
            lock (Sync)
            {
                return _descriptor ?? throw new InvalidOperationException($"No Jaz type descriptor is registered for {typeof(T).Name}.");
            }
        }
    }
}
