using System.Linq;
using Godot;

namespace InModifiedYear.Modding;

[GlobalClass]
public abstract partial class IdentifiableResource : Resource
{
    [Export] public string Id { get; set; } = string.Empty;
    [Export] public string DisplayName { get; set; } = string.Empty;
    [Export(PropertyHint.MultilineText)] public string Description { get; set; } = string.Empty;
    [Export] public string SourceModId { get; set; } = "core";

    public virtual bool Validate(out string error)
    {
        if (string.IsNullOrEmpty(Id) || Id.Any(char.IsWhiteSpace))
        {
            error = "Resource Id must be nonempty and contain no whitespace.";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
