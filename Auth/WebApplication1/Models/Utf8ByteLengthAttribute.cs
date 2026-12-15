using System.ComponentModel.DataAnnotations;
using System.Text;

namespace BackEnd.Models;

[AttributeUsage(AttributeTargets.Property)]
public sealed class Utf8ByteLengthAttribute(int maximumBytes) : ValidationAttribute
{
    public override bool IsValid(object? value) =>
        value is null || value is string text && Encoding.UTF8.GetByteCount(text) <= maximumBytes;

    public override string FormatErrorMessage(string name) =>
        $"Поле {name} должно занимать не более {maximumBytes} байт в UTF-8.";
}
