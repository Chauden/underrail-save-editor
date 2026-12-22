using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace UnderrailSaveEditor.Core
{
    /// <summary>The character's ability collection an ability belongs to.</summary>
    public enum AbilityKind
    {
        Psi,
        SpecialAbility,
        SpecialAttack,
    }

    /// <summary>An activated ability ("capability" in the game's code): a psi ability, a special ability or a special attack.</summary>
    public sealed class AbilityInfo
    {
        internal AbilityInfo(GameRuntime rt, string id, object capability, AbilityKind kind, string school)
        {
            _rt = rt;
            Id = id;
            GameObject = capability;
            Kind = kind;
            School = school;
            DisplayName = Read("LocalizedName");
            if (string.IsNullOrWhiteSpace(DisplayName) || DisplayName.StartsWith("{", StringComparison.Ordinal))
                DisplayName = Read("Name");
            if (string.IsNullOrWhiteSpace(DisplayName))
                DisplayName = Text.Humanize(id);
        }

        private readonly GameRuntime _rt;
        private readonly List<FeatInfo> _grantedBy = new List<FeatInfo>();
        private string _description;
        private string _iconName;

        /// <summary>The icon the game gives to abilities without one of their own (creatures' ones, mostly).</summary>
        internal const string PlaceholderIcon = "Misc.0";

        /// <summary>The name in the game's capability registry; saves store it in lower case.</summary>
        public string Id { get; }
        public string DisplayName { get; }
        public AbilityKind Kind { get; internal set; }

        /// <summary>Psi abilities: the school's name ("Thought Control"); otherwise null.</summary>
        public string School { get; }

        /// <summary>Feats that give the ability to a character.</summary>
        public IReadOnlyList<FeatInfo> GrantedBy => _grantedBy;

        /// <summary>A new character has it without any feat.</summary>
        public bool Innate { get; internal set; }

        /// <summary>
        /// The player gets it as a character ability: a psi ability with its own icon, a feat's ability or an innate one.
        /// The rest come from items or vehicles, or belong to creatures.
        /// </summary>
        public bool ForPlayer => Innate || _grantedBy.Count > 0 || (Kind == AbilityKind.Psi && IconName != null && IconName != PlaceholderIcon);

        /// <summary>
        /// Not meant for the player, but the game has an icon of its own and a description for it, so it can be offered as a "debug" ability.
        /// Says nothing about whether it works on a player character.
        /// </summary>
        public bool IsDebug => !ForPlayer && IconName != null && IconName != PlaceholderIcon && Description.Length > 0;

        /// <summary>The game's icon name, or null if it has no icon.</summary>
        public string IconName => (_iconName ?? (_iconName = _rt.AbilityIconName(this) ?? "")).Length == 0 ? null : _iconName;

        /// <summary>
        /// The game's description. Its numbers depend on the character using the ability, so they are shown as "X".
        /// </summary>
        public string Description => _description ?? (_description = _rt.AbilityDescription(this));

        internal object GameObject { get; }

        /// <summary>Names the game's data files may know the ability by.</summary>
        internal IEnumerable<string> Keys => new[] { Read("TechnicalName"), Id, Read("Name")?.Replace(" ", "").Replace("-", "") }
            .Where(k => !string.IsNullOrWhiteSpace(k)).Distinct();

        internal void AddSource(FeatInfo feat) => _grantedBy.Add(feat);

        private string Read(string property)
        {
            try { return GameObject.GetType().GetProperty(property)?.GetValue(GameObject) as string; }
            catch (Exception) { return null; } // a few getters need in-game services
        }

        public override string ToString() => DisplayName;
    }

    public sealed partial class GameRuntime
    {
        private static readonly string[] AbilityTextFiles = { "Psi", "SpecialAbilities", "SpecialAttacks" };
        /// <summary>
        /// Abilities (registry names) that characters in real saves have without a feat, but that a character made outside a game lacks.
        /// </summary>
        private static readonly string[] StartingAbilities = { "Lock", "Pickpocket" };
        private IReadOnlyList<AbilityInfo> _abilities;
        private FieldInfo _abilityListField, _abilityNameField;

        /// <summary>The sorted list of references in an ability collection.</summary>
        internal FieldInfo AbilityListField => _abilityListField ?? (_abilityListField = Il.FieldForKey(TypeForTag("CS4"), "CS4:SL"));

        /// <summary>The registry name in an ability reference.</summary>
        internal FieldInfo AbilityNameField => _abilityNameField ?? (_abilityNameField = Il.FieldForKey(TypeForTag("CR"), "CR:CFTN"));

        /// <summary>The base class of every ability: the type of the capability reference's ("CR") real property Value.</summary>
        internal Type CapabilityType => (TypeForTag("CR").GetProperty("Value") ?? throw new MissingMemberException("CR", "Value")).PropertyType;

        /// <summary>Every ability in the game, including those of items and creatures (see <see cref="AbilityInfo.ForPlayer"/>).</summary>
        public IReadOnlyList<AbilityInfo> Abilities => _abilities ?? (_abilities = BuildAbilityCatalog());

        /// <summary>
        /// Like the game's capability registry: every capability class with a name attribute ([x("Cryokinesis")]).
        /// </summary>
        private IReadOnlyList<AbilityInfo> BuildAbilityCatalog()
        {
            var baseType = CapabilityType;
            // The name attribute is the one most capabilities carry; others hold a serialization tag or editor settings.
            var named = _types.Where(t => !t.IsAbstract && !t.IsGenericTypeDefinition && baseType.IsAssignableFrom(t))
                .SelectMany(t => t.GetCustomAttributesData()
                    .Where(a => a.AttributeType.Assembly == Assembly && a.ConstructorArguments.Count == 1
                        && a.ConstructorArguments[0].Value is string s && s.Length > 0 && !IsTagOf(s, t))
                    .Select(a => (Type: t, Attribute: a.AttributeType, Name: (string)a.ConstructorArguments[0].Value)))
                .GroupBy(x => x.Attribute).OrderByDescending(g => g.Count()).FirstOrDefault()
                ?? throw new MissingMemberException("no named abilities");

            var weaponAttack = named.FirstOrDefault(x => x.Name.Equals("AimedShot", StringComparison.OrdinalIgnoreCase)).Type?.BaseType;
            // Invoked psi abilities have the real property School; sustained ones (Force Emission) a method returning the same enum.
            var school = named.Select(x => x.Type.GetProperty("School")).FirstOrDefault(p => p != null && p.PropertyType.IsEnum)?.PropertyType
                ?? throw new MissingMemberException("psi abilities", "School");

            var byId = new Dictionary<string, AbilityInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in named)
            {
                object capability;
                try { capability = Activator.CreateInstance(x.Type, true); }
                catch (Exception) { continue; }
                var schoolName = SchoolOf(capability, school);
                var kind = schoolName != null ? AbilityKind.Psi
                    : weaponAttack != null && weaponAttack != baseType && weaponAttack.IsAssignableFrom(x.Type) ? AbilityKind.SpecialAttack
                    : AbilityKind.SpecialAbility;
                byId[x.Name] = new AbilityInfo(this, x.Name, capability, kind, schoolName);
            }
            FindSources(byId);
            return byId.Values.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private bool IsTagOf(string s, Type type)
        {
            try { return TypeForTag(s) == type; }
            catch (Exception) { return false; } // the binder throws for unknown tags
        }

        private static string SchoolOf(object capability, Type schoolEnum)
        {
            var getter = capability.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.ReturnType == schoolEnum && m.GetParameters().Length == 0);
            if (getter == null)
                return null;
            try { return Text.Humanize(getter.Invoke(capability, null).ToString()); }
            catch (Exception) { return "Psi"; }
        }

        /// <summary>
        /// Lets the game say which abilities feats give and in which collection they go: gives each feat to its own
        /// throwaway character and looks at what appeared.
        /// </summary>
        private void FindSources(IDictionary<string, AbilityInfo> byId)
        {
            Character NewCharacter() => new Character(this, Activator.CreateInstance(TypeForTag("P2"), true));

            var innate = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var blank = NewCharacter();
            // Changing a base ability makes the game recalculate the character, which gives it Burst. Without this,
            // Burst would seem to come from the feats that raise a base ability.
            try
            {
                var stat = blank.BaseAbilities.First();
                blank.SetBaseAbility(stat.Name, stat.Value + 1);
            }
            catch (Exception) { }
            foreach (var (kind, id) in blank.AbilityIds())
            {
                innate.Add(id);
                if (byId.TryGetValue(id, out var ability))
                {
                    ability.Innate = true;
                    ability.Kind = kind;
                }
            }
            foreach (var id in StartingAbilities)
            {
                if (byId.TryGetValue(id, out var ability))
                    ability.Innate = true;
            }
            foreach (var feat in Feats)
            {
                List<(AbilityKind Kind, string Id)> given;
                try
                {
                    var character = NewCharacter();
                    character.AddFeat(feat);
                    given = character.AbilityIds().Where(a => !innate.Contains(a.Id)).ToList();
                }
                catch (Exception) { continue; } // a feat whose logic needs a running game
                foreach (var (kind, id) in given)
                {
                    if (!byId.TryGetValue(id, out var ability))
                        continue;
                    ability.Kind = kind;
                    ability.AddSource(feat);
                }
            }
        }

        /// <summary>A new capability reference ("CR") to an ability, as the character's collections hold them.</summary>
        internal object AbilityReference(string id)
        {
            var type = TypeForTag("CR");
            id = id.ToLowerInvariant();
            var reference = Activator.CreateInstance(type, id);
            if (AbilityNameField.GetValue(reference) as string != id)
                throw new InvalidOperationException($"The game's reference to '{id}' does not name it.");
            return reference;
        }

        /// <summary>
        /// The ability's icon: what its icon method (string X(context)) answers without a context, else the icon named after it.
        /// </summary>
        internal string AbilityIconName(AbilityInfo ability)
        {
            var names = new List<string>();
            foreach (var key in ability.Keys)
            {
                if (ability.Kind == AbilityKind.Psi)
                    names.Add("Psi." + key);
                names.Add(key);
            }
            foreach (var m in ability.GameObject.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.IsVirtual && !m.IsSpecialName && m.ReturnType == typeof(string) && !m.ContainsGenericParameters && m.GetParameters().Length == 1
                    && !m.GetParameters()[0].ParameterType.IsValueType && m.GetParameters()[0].ParameterType != typeof(string)
                    && m.GetParameters()[0].ParameterType != typeof(object)))
            {
                try
                {
                    if (m.Invoke(ability.GameObject, new object[] { null }) is string name)
                        names.Insert(0, name);
                }
                catch (Exception) { } // a text that needs the character (description, ...)
            }
            return names.OrderBy(n => n == AbilityInfo.PlaceholderIcon).FirstOrDefault(n => Images.Icon(n) != null);
        }

        internal string AbilityDescription(AbilityInfo ability)
        {
            foreach (var file in AbilityTextFiles)
            {
                foreach (var key in ability.Keys)
                {
                    var text = Localize(file + "/" + key);
                    if (!string.IsNullOrWhiteSpace(text) && text.IndexOf(file + "/", StringComparison.OrdinalIgnoreCase) < 0)
                        return Regex.Replace(text, @"\{\d+[^}]*\}", "X").Trim();
                }
            }
            return "";
        }
    }
}
