namespace Yakku.Application.Users.DTOs
{
    public class AnonymousNameResponse
    {
        public string AnonymousName { get; set; } = string.Empty;

        /// <summary>For a generated (not yet saved) name: when it stops being held for the user. Null once saved.</summary>
        public DateTime? ExpiresAt { get; set; }
    }
}
