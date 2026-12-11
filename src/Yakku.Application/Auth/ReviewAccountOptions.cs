
namespace Yakku.Application.Auth
{
    /// <summary>
    /// Config-driven review/test accounts that authenticate using one shared
    /// fixed OTP and never receive SMS messages.
    ///
    /// Bound from Otp:ReviewAccount:*
    ///
    /// Environment variables:
    /// Otp__ReviewAccount__Enabled
    /// Otp__ReviewAccount__PhoneNumber
    /// Otp__ReviewAccount__Code
    ///
    /// PhoneNumber accepts multiple comma-separated Indian mobile numbers.
    /// </summary>
    public sealed class ReviewAccountOptions
    {
        public const string SectionName = "Otp:ReviewAccount";

        public const string EnabledVariable =
            "Otp__ReviewAccount__Enabled";

        public const string PhoneNumberVariable =
            "Otp__ReviewAccount__PhoneNumber";

        public const string CodeVariable =
            "Otp__ReviewAccount__Code";

        private readonly List<string> _errors = [];

        private ReviewAccountOptions()
        {
        }

        /// <summary>
        /// No review accounts. Normal OTP authentication applies to everyone.
        /// </summary>
        public static ReviewAccountOptions Disabled { get; } = new();

        public bool Enabled { get; private init; }

        /// <summary>
        /// All configured review phone numbers in normalized E.164 format.
        /// Empty when disabled.
        /// </summary>
        public IReadOnlyList<string> PhoneNumbers { get; private init; }
            = Array.Empty<string>();

        /// <summary>
        /// Backward-compatible property containing the first configured
        /// review phone number. Empty when disabled.
        /// </summary>
        public string PhoneNumber { get; private init; } = string.Empty;

        /// <summary>
        /// Shared fixed OTP for all configured review accounts.
        /// Server-side only.
        /// </summary>
        public string Code { get; private init; } = string.Empty;

        public IReadOnlyList<string> Errors => _errors;

        /// <summary>
        /// Builds validated options from raw configuration values.
        /// Multiple comma-separated phone numbers are supported.
        /// </summary>
        public static ReviewAccountOptions Create(
            string? enabled,
            string? phoneNumber,
            string? code)
        {
            var errors = new List<string>();

            var isEnabled = false;
            var enabledRaw = Clean(enabled);

            if (enabledRaw is not null)
            {
                switch (enabledRaw.ToLowerInvariant())
                {
                    case "true":
                    case "1":
                        isEnabled = true;
                        break;

                    case "false":
                    case "0":
                        break;

                    default:
                        errors.Add(
                            $"{EnabledVariable} must be true or false.");
                        break;
                }
            }

            if (!isEnabled)
            {
                var invalid = new ReviewAccountOptions();
                invalid._errors.AddRange(errors);

                return errors.Count == 0
                    ? Disabled
                    : invalid;
            }

            var normalizedPhoneNumbers = new List<string>();

            var phoneRaw = Clean(phoneNumber);

            if (phoneRaw is null)
            {
                errors.Add(
                    $"{PhoneNumberVariable} must contain at least one valid Indian mobile number.");
            }
            else
            {
                var configuredNumbers = phoneRaw.Split(
                    ',',
                    StringSplitOptions.RemoveEmptyEntries |
                    StringSplitOptions.TrimEntries);

                if (configuredNumbers.Length == 0)
                {
                    errors.Add(
                        $"{PhoneNumberVariable} must contain at least one valid Indian mobile number.");
                }
                else
                {
                    var uniqueNumbers = new HashSet<string>(
                        StringComparer.Ordinal);

                    foreach (var configuredNumber in configuredNumbers)
                    {
                        if (!PhoneNumberNormalizer.TryNormalize(
                                configuredNumber,
                                out var normalizedPhone)
                            || !IndianMobileNumber.IsValid(normalizedPhone))
                        {
                            errors.Add(
                                $"{PhoneNumberVariable} contains an invalid Indian mobile number. Each number must be in the form +91 followed by ten digits.");

                            continue;
                        }

                        // Avoid duplicate review accounts.
                        if (uniqueNumbers.Add(normalizedPhone))
                        {
                            normalizedPhoneNumbers.Add(normalizedPhone);
                        }
                    }
                }
            }

            var codeRaw = Clean(code) ?? string.Empty;

            if (codeRaw.Length != OtpOptions.Length
                || codeRaw.Any(
                    character => character is < '0' or > '9'))
            {
                errors.Add(
                    $"{CodeVariable} must be exactly {OtpOptions.Length} digits.");

                codeRaw = string.Empty;
            }

            var options = new ReviewAccountOptions
            {
                Enabled = true,
                PhoneNumbers = normalizedPhoneNumbers.AsReadOnly(),
                PhoneNumber = normalizedPhoneNumbers.FirstOrDefault()
                    ?? string.Empty,
                Code = codeRaw
            };

            options._errors.AddRange(errors);

            return options;
        }

        /// <summary>
        /// Returns true when the supplied normalized phone number belongs
        /// to any configured review account.
        /// </summary>
        public bool IsReviewAccount(string normalizedPhoneNumber)
        {
            return Enabled
                && _errors.Count == 0
                && PhoneNumbers.Contains(
                    normalizedPhoneNumber,
                    StringComparer.Ordinal);
        }

        /// <summary>
        /// Prevents application startup with invalid review account settings.
        /// Error messages never expose configured phone numbers or OTP values.
        /// </summary>
        public void ThrowIfInvalid()
        {
            if (_errors.Count == 0)
            {
                return;
            }

            throw new InvalidOperationException(
                "Invalid review account configuration. "
                + string.Join(" ", _errors)
                + $" Fix the values, or set {EnabledVariable}=false to turn the review account off.");
        }

        public override string ToString()
        {
            return
                $"ReviewAccountOptions {{ " +
                $"Enabled = {Enabled}, " +
                $"PhoneNumbersConfigured = {PhoneNumbers.Count}, " +
                $"CodeConfigured = {Code.Length > 0} }}";
        }

        private static string? Clean(string? value)
        {
            var trimmed = value?
                .Trim()
                .Trim('"')
                .Trim('\'')
                .Trim();

            return string.IsNullOrEmpty(trimmed)
                ? null
                : trimmed;
        }
    }
}
