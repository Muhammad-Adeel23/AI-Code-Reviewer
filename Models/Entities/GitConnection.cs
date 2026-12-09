using System;
using System.Collections.Generic;

namespace Models.Entities;

public partial class GitConnection
{
    public int Id { get; set; }

    public int UserId { get; set; }

    public string Provider { get; set; } = null!;

    public string ExternalUserId { get; set; } = null!;

    public string Login { get; set; } = null!;

    public string? DisplayName { get; set; }

    public string? AvatarUrl { get; set; }

    public string AccessToken { get; set; } = null!;

    public string? RefreshToken { get; set; }

    public DateTime? ExpiresAt { get; set; }

    public string? Scopes { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual User User { get; set; } = null!;
}
