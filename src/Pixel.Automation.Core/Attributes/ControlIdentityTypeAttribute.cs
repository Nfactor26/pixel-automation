using System;

namespace Pixel.Automation.Core.Attributes;

/// <summary>Declares a control identity type supported by an application implementation.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class ControlIdentityTypeAttribute : Attribute
{
    public Type IdentityType { get; }

    public ControlIdentityTypeAttribute(Type identityType)
    {
        IdentityType = identityType ?? throw new ArgumentNullException(nameof(identityType));
    }
}
