using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Media;
using UnderrailSaveEditor.App.Services;
using UnderrailSaveEditor.Core;

namespace UnderrailSaveEditor.App.ViewModels
{
    /// <summary>One ability tile: lit when the character has the ability; clicking it adds or removes it.</summary>
    public class AbilityToggleModel : ViewModelBase
    {
        private readonly SpecialAbilitiesTabViewModel _parent;
        private bool _isActive;

        public AbilityToggleModel(SpecialAbilitiesTabViewModel parent, AbilityInfo ability)
        {
            _parent = parent;
            Ability = ability;
        }

        public AbilityInfo Ability { get; }
        public string DisplayName => Ability.DisplayName;
        public ImageSource Icon => GameIcons.Icon(Ability.IconName);
        public string Description => Ability.Description;

        /// <summary>Shows the "Debug" tag: the game doesn't give this ability to the player.</summary>
        public bool IsDebug => Ability.IsDebug;

        public string Source => Ability.GrantedBy.Count > 0 ? "Feat: " + string.Join(", ", Ability.GrantedBy.Select(f => f.DisplayName))
            : Ability.ForPlayer ? ""
            : "Used by items, vehicles or creatures; it may do nothing or misbehave on a player character";

        public bool IsActive
        {
            get => _isActive;
            set
            {
                if (SetProperty(ref _isActive, value))
                    _parent.OnAbilityToggled(this);
            }
        }
    }

    /// <summary>A titled block of tiles: a psi school, the special abilities, the special attacks or the debug skills.</summary>
    public class AbilityGroup
    {
        public AbilityGroup(string title, IReadOnlyList<AbilityToggleModel> abilities)
        {
            Title = title;
            Abilities = abilities;
        }

        public string Title { get; }
        public IReadOnlyList<AbilityToggleModel> Abilities { get; }
    }

    /// <summary>Psi abilities, special abilities and special attacks as a grid of icons.</summary>
    public class SpecialAbilitiesTabViewModel : TabViewModelBase
    {
        private readonly List<AbilityToggleModel> _all = new List<AbilityToggleModel>();
        private string _searchText;
        private bool _showOther;
        private string _notice = "";

        public ObservableCollection<AbilityGroup> Groups { get; } = new ObservableCollection<AbilityGroup>();

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                    BuildGroups();
            }
        }

        /// <summary>Also list the item, vehicle and creature abilities without an icon of their own or a description.</summary>
        public bool ShowOther
        {
            get => _showOther;
            set
            {
                if (SetProperty(ref _showOther, value))
                    BuildGroups();
            }
        }

        public int ActiveCount => _all.Count(a => a.IsActive);

        /// <summary>Why the tab is empty, or that the character can't use psi abilities yet; "" if neither.</summary>
        public string Notice
        {
            get => _notice;
            private set => SetProperty(ref _notice, value);
        }

        protected override void OnLoad()
        {
            if (_all.Count == 0)
            {
                // Unlike the other tabs' hooks, a failure here must not keep the save from loading.
                var problem = Save.Runtime.CheckAbilities();
                if (problem != null)
                {
                    Notice = "Abilities can't be edited with this version of the game: " + problem;
                    return;
                }
                foreach (var ability in Save.Runtime.Abilities)
                    _all.Add(new AbilityToggleModel(this, ability));
            }
            OnRefresh();
            BuildGroups();
        }

        protected override void OnRefresh()
        {
            if (_all.Count == 0)
                return;
            var owned = new HashSet<AbilityInfo>(Save.Player.Abilities);
            foreach (var ability in _all)
                ability.IsActive = owned.Contains(ability.Ability);
            Notice = Save.Player.PsiEmpathy ? "" : "The character doesn't have the Psi Empathy feat, which psi abilities need. You can add it in the Feats tab.";
            OnPropertyChanged(nameof(ActiveCount));
        }

        public void OnAbilityToggled(AbilityToggleModel ability)
        {
            Edit(() =>
            {
                if (ability.IsActive)
                    Save.Player.AddAbility(ability.Ability);
                else
                    Save.Player.RemoveAbility(ability.Ability);
            });
        }

        /// <summary>Tiles keep their place when toggled; abilities the character has are listed whatever their origin.</summary>
        private void BuildGroups()
        {
            Groups.Clear();
            var visible = _all
                .Where(a => ShowOther || a.IsActive || a.Ability.ForPlayer || a.IsDebug)
                .Where(a => string.IsNullOrWhiteSpace(SearchText) || a.DisplayName.IndexOf(SearchText, StringComparison.OrdinalIgnoreCase) >= 0);
            foreach (var group in visible.GroupBy(a => Title(a.Ability)).OrderBy(g => g.First().IsDebug).ThenBy(g => g.First().Ability.Kind).ThenBy(g => g.Key))
                Groups.Add(new AbilityGroup(group.Key, group.ToList()));
        }

        private static string Title(AbilityInfo ability) =>
            ability.IsDebug ? "Debug Skills"
            : ability.Kind == AbilityKind.Psi ? "Psi: " + ability.School
            : ability.Kind == AbilityKind.SpecialAbility ? "Special abilities"
            : "Special attacks";
    }
}
