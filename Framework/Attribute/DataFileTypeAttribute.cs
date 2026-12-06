namespace RumDice.Framework;

/// <summary>
/// 声明该类型在本地 JSON 文件中对应的稳定 <c>fileType</c> 标识。
/// 省略 <paramref name="name"/> 时默认使用当前类型的短名称。
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
public sealed class DataFileTypeAttribute : Attribute {
    public string? Name { get; }

    public DataFileTypeAttribute(string? name = null) {
        if (name is not null && string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("File type name cannot be empty or whitespace.", nameof(name));
        Name = name;
    }
}
