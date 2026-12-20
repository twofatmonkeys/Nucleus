using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;

namespace TFM.Nucleus
{
    /// <summary>
    /// The one rule for an enum stored as its name (<c>[DatabaseColumn(EnumAsText = true)]</c>): a
    /// value is written as its member's declared name, and a stored name is read back ignoring
    /// case. A number, or a name no member has, is never read as a value, because a stored name
    /// that matched nothing would otherwise become whatever member a number happened to give.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class EnumText
    {
        private static readonly ConcurrentDictionary<Type, Dictionary<string, object>> _byName = [];

        /// <summary>The enum a property of <paramref name="propertyType"/> holds, a nullable one unwrapped; null for any other type.</summary>
        public static Type? EnumTypeOf(Type propertyType)
        {
            ArgumentNullException.ThrowIfNull(propertyType);
            var type = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
            return type.IsEnum ? type : null;
        }

        /// <summary>
        /// The member of <paramref name="enumType"/> named <paramref name="text"/>, ignoring case.
        /// Throws, naming <paramref name="where"/>, for anything else.
        /// </summary>
        public static object Parse(Type enumType, string text, string where)
        {
            ArgumentNullException.ThrowIfNull(enumType);
            ArgumentNullException.ThrowIfNull(text);
            var names = _byName.GetOrAdd(enumType, static t =>
            {
                var map = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (var name in Enum.GetNames(t))
                    map[name] = Enum.Parse(t, name);
                return map;
            });
            return names.TryGetValue(text.Trim(), out var value)
                ? value
                : throw new InvalidOperationException(
                    $"{where} holds '{text}', which is not the name of a {enumType.Name} member ({string.Join(", ", Enum.GetNames(enumType))}).");
        }

        /// <summary>
        /// The declared name of <paramref name="value"/>, an <paramref name="enumType"/> or its
        /// number. Throws, naming <paramref name="where"/>, for a number no member has.
        /// </summary>
        public static string Name(Type enumType, object value, string where)
        {
            ArgumentNullException.ThrowIfNull(enumType);
            ArgumentNullException.ThrowIfNull(value);
            if (value is string text)
                return Enum.GetName(enumType, Parse(enumType, text, where))!;
            return Enum.GetName(enumType, Enum.ToObject(enumType, value))
                ?? throw new InvalidOperationException(
                    $"{where} is stored as a {enumType.Name} member's name, and {value} is the value of no member, so it has no name to store.");
        }
    }
}
