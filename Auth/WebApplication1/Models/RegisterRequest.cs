using System.ComponentModel.DataAnnotations;

namespace BackEnd.Models;

public class RegisterRequest
{
    [Required, StringLength(100)]
    public string NickName { get; set; } = string.Empty;

    [Required, EmailAddress, StringLength(254)]
    public string Email { get; set; } = string.Empty;

    [Required, Utf8ByteLength(72)]
    public string Password { get; set; } = string.Empty;
}
