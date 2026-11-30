namespace Vertex
{
    /// <summary>
    /// A set of values kept in a file of its own (a <c>.asset</c>), not on an object: a weapon's damage and fire rate, an
    /// enemy's health, a loot table. Make a class of your own from it with the values as public fields or properties,
    /// then make files of it in the editor (Create › Data Asset) and fill them in the inspector:
    /// <code>
    /// public class WeaponData : DataAsset
    /// {
    ///     public float Damage = 10;
    ///     public float ShotsPerSecond = 4;
    ///     public Prefab? Bullet;
    /// }
    /// </code>
    /// A component's <c>public WeaponData? Weapon;</c> then gets a slot to pick one in. Everything given the same file
    /// shares it, as with materials: change it in the editor and they all change. Load one in code with
    /// <see cref="Assets.LoadData{T}"/>.
    /// </summary>
    public abstract class DataAsset
    {
        /// <summary>The end of a data asset's file name.</summary>
        public const string Extension = ".asset";

        /// <summary>The file it was loaded from; null for one made in code (which is saved inside whatever has it).</summary>
        public string? Source { get; internal set; }

        /// <summary>Its file's name, without the ".asset" (or its type's name, made in code).</summary>
        public string Name => Source != null ? Path.GetFileNameWithoutExtension(Source) : GetType().Name;

        /// <summary>
        /// Called once its values have been read from its file (and again when the file changes): for working out
        /// anything that follows from them.
        /// </summary>
        protected internal virtual void OnLoaded()
        {
        }

        public override string ToString() => Name;
    }
}
