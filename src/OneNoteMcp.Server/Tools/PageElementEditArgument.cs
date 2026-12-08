using System.ComponentModel;
using System.Text.Json.Serialization;
using OneNoteMcp.Xml;

namespace OneNoteMcp.Server.Tools;

/// <summary><c>update_page_elements</c>'s <c>op</c> on the wire (AD-14); Xml's <see cref="ElementEditOp"/> stays free of wire concerns.</summary>
[JsonConverter(typeof(StrictStringEnumConverter<PageElementOpArgument>))]
public enum PageElementOpArgument
{
    [JsonStringEnumMemberName("replace")]
    Replace,

    [JsonStringEnumMemberName("insertBefore")]
    InsertBefore,

    [JsonStringEnumMemberName("insertAfter")]
    InsertAfter,

    [JsonStringEnumMemberName("append")]
    Append,

    [JsonStringEnumMemberName("remove")]
    Remove,
}

/// <summary>
/// One edit of <c>update_page_elements</c> (spine AD-7 Element edits): <c>{op, target, xml?}</c>. Members are optional on the
/// wire so a missing one is refused with its own message (<see cref="ElementEdits.CheckShape"/>), never defaulted.
/// </summary>
public sealed record PageElementEditArgument(
    [property: Description("replace, insertBefore, insertAfter, append or remove.")] PageElementOpArgument? Op = null,
    [property: Description("The objectID the edit acts on, from get_page_content.")] string? Target = null,
    [property: Description("For every op but remove: one one:OE or one:Row element that declares the OneNote 2013 namespace itself.")] string? Xml = null)
{
    public ElementEdit ToCore() => new(
        Op switch
        {
            PageElementOpArgument.Replace => ElementEditOp.Replace,
            PageElementOpArgument.InsertBefore => ElementEditOp.InsertBefore,
            PageElementOpArgument.InsertAfter => ElementEditOp.InsertAfter,
            PageElementOpArgument.Append => ElementEditOp.Append,
            PageElementOpArgument.Remove => ElementEditOp.Remove,
            _ => null,
        },
        Target,
        Xml);
}
