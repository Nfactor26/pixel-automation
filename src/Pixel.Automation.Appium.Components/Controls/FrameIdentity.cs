using Pixel.Automation.Core;
using Pixel.Automation.Core.Controls;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace Pixel.Automation.Appium.Components;

[DataContract]
[Serializable]
public class FrameIdentity : NotifyPropertyChanged, IValidatableObject
{

    string findByStrategy;
    /// <summary>
    ///  FindBy strategy used to search for a control.
    ///  For ex : id,name,css3selector,etc.
    /// </summary>
    [DataMember(IsRequired = true, Order = 10)]
    [Display(Name = "Find By", GroupName = "Configuration", Order = 10, Description = "FindBy strategy used to search for frame. Supported values are Id, Name, Index, CssSelector, XPath")]
    [DisallowNull]
    [RegularExpression("^(?:Id|Name|Index|CssSelector|XPath)$(?![\\s\\S])")]
    public virtual string FindByStrategy
    {
        get
        {
            return findByStrategy;
        }
        set
        {
            if (value != findByStrategy)
            {
                findByStrategy = value;
                if (AvilableIdentifiers?.Any(a => a.AttributeName.Equals(value)) ?? false)
                {
                    Identifier = AvilableIdentifiers.
                             First(a => a.AttributeName.Equals(value)).AttributeValue;
                }
            }
        }
    }

    /// <summary>
    /// Identifier used to search for the control i.e. name of control if FindByStrategy is name,etc.
    /// </summary>
    [DataMember(IsRequired = true, Order = 20)]
    [Display(Name = "Identifier", GroupName = "Configuration", Order = 20, Description = "Identifier used to search for the control")]
    [Required]
    public virtual string Identifier
    {
        get; set;
    }

    /// <summary>
    /// Holds all the identifiers captured at design time
    /// </summary>
    [DataMember(IsRequired = true, Order = 30)]
    [Browsable(false)]
    public List<ControlIdentifier> AvilableIdentifiers = new List<ControlIdentifier>();

    public FrameIdentity()
    {
        FindByStrategy = "Name";
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(FindByStrategy))
            yield return new ValidationResult("A frame find-by strategy is required.", new[] { nameof(FindByStrategy) });

        if (string.Equals(FindByStrategy, "Index", StringComparison.Ordinal)
            && !TryParseFrameIndex(Identifier, out _))
        {
            yield return new ValidationResult("Frame index must be a nonnegative 32-bit integer.", new[] { nameof(Identifier) });
        }
    }

    public int ParseFrameIndex()
    {
        if (!TryParseFrameIndex(Identifier, out var index))
            throw new FormatException("Frame index must be a nonnegative 32-bit integer.");
        return index;
    }

    private static bool TryParseFrameIndex(string value, out int index) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out index) && index >= 0;

    public override string ToString()
    {
        return $"Frame -> FindBy:{this.findByStrategy}|Identifier:{this.Identifier}";
    }

}

public class FrameEqualityComparer : IEqualityComparer<FrameIdentity>
{
    public bool Equals(FrameIdentity x, FrameIdentity y)
    {
        if (Object.ReferenceEquals(x, y))
        {
            return true;
        }
        return x.FindByStrategy.Equals(y.FindByStrategy) && x.Identifier.Equals(y.Identifier);

    }

    public int GetHashCode(FrameIdentity obj)
    {
        return obj.GetHashCode();
    }
}
