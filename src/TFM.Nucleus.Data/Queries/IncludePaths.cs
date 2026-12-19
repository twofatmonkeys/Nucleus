using System;

namespace TFM.Nucleus.Data.Queries
{
    /// <summary>
    /// What a load includes, named by a path of properties from the loaded type: <c>Naps</c>, or
    /// <c>Residents.Keeper</c> for what the loaded type's members hold. Each step is a child
    /// collection, a linked collection or a <c>[LinkedObject]</c> of the type the step before it
    /// reaches, and a path includes every step along it, so <c>Residents.Keeper</c> includes the
    /// residents too.
    /// </summary>
    internal static class IncludePaths
    {
        /// <summary>A path a load includes, as given, and its steps.</summary>
        public readonly record struct Resolved(string Path, IPropertySchema[] Steps);

        /// <summary>Separates the steps of a path.</summary>
        public const char Separator = '.';

        /// <summary>
        /// The steps of <paramref name="path"/> from <paramref name="root"/>. Throws an
        /// <see cref="ArgumentException"/> naming the step that is not a child collection, a
        /// linked collection or a <c>[LinkedObject]</c> of the type it is read on.
        /// </summary>
        public static IPropertySchema[] Resolve(IObjectSchema root, string path)
        {
            ArgumentNullException.ThrowIfNull(root);
            ArgumentNullException.ThrowIfNull(path);
            var names = path.Split(Separator);
            var steps = new IPropertySchema[names.Length];
            var schema = root;
            for (var i = 0; i < names.Length; i++)
            {
                steps[i] = Find(schema, names[i]) ?? throw new ArgumentException(
                    $"{schema.Name}.{names[i]} is not a child collection, a linked collection or a [LinkedObject] property" +
                    (names.Length > 1 ? $", in the include path {root.Name}.{path}." : "."), nameof(path));
                if (i < names.Length - 1)
                    schema = schema.GetObjectSchema(Reaches(steps[i]));
            }
            return steps;
        }

        /// <summary>The type a step's rows are: the child type, the many type, or the referenced type.</summary>
        public static Type Reaches(IPropertySchema step) =>
            step.IsLinkedCollection ? step.LinkedType!
            : step.IsLinkedObject ? step.Type
            : step.ChildType ?? step.Type.GetGenericArguments()[0];

        private static IPropertySchema? Find(IObjectSchema schema, string name)
        {
            if (schema.HasNucleusChildCollections)
                foreach (var property in schema.NucleusChildCollectionProperties!)
                    if (property.Name == name)
                        return property;
            if (schema.HasLinkedObjects)
                foreach (var property in schema.LinkedObjectProperties!)
                    if (property.Name == name)
                        return property;
            if (schema.HasLinkedCollections)
                foreach (var property in schema.LinkedCollectionProperties)
                    if (property.Name == name)
                        return property;
            return null;
        }
    }
}
