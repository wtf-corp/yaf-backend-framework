using YAF.Application.Validation;
using YAF.Core.Results;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Registrations.Domain.Attendees;

namespace YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;

/// <summary>Checks the shape of <see cref="RegisterAttendeeCommand"/>; the attendee itself checks its invariants.</summary>
internal sealed class RegisterAttendeeValidator : Validator<RegisterAttendeeCommand>
{
    // The longest values, in characters, that the store keeps: the encrypted members' clear lengths, from which the store derives the
    // lengths of their ciphertext columns, and the length of the family name's column, which is in clear.
    private const int GivenNameMaxLength = 100;
    private const int FamilyNameMaxLength = 100;
    private const int DietaryNoteMaxLength = 500;

    public RegisterAttendeeValidator()
    {
        Rule(x => x.Email).Must(email => email is not null && EmailAddress.Create(email).IsSuccess, ValueObjectErrors.InvalidEmailAddress);
        Rule(x => x.GivenName).NotEmpty(Attendee.Errors.GivenNameRequired).MaxLength(GivenNameMaxLength, Errors.GivenNameTooLong);
        Rule(x => x.FamilyName).NotEmpty(Attendee.Errors.FamilyNameRequired).MaxLength(FamilyNameMaxLength, Errors.FamilyNameTooLong);
        Rule(x => x.DietaryNote).MaxLength(DietaryNoteMaxLength, Errors.DietaryNoteTooLong);
    }

    /// <summary>The errors of the input of <see cref="RegisterAttendeeCommand"/>.</summary>
    internal sealed class Errors : IErrorCatalog
    {
        /// <summary>The given name is longer than <c>{MaxLength}</c> characters.</summary>
        public static readonly ErrorDescriptor GivenNameTooLong = Error.Validation("An attendee's given name has at most {MaxLength} characters.");

        /// <summary>The family name is longer than <c>{MaxLength}</c> characters.</summary>
        public static readonly ErrorDescriptor FamilyNameTooLong = Error.Validation("An attendee's family name has at most {MaxLength} characters.");

        /// <summary>The dietary note is longer than <c>{MaxLength}</c> characters.</summary>
        public static readonly ErrorDescriptor DietaryNoteTooLong = Error.Validation("An attendee's dietary note has at most {MaxLength} characters.");

        private Errors()
        {
        }
    }
}
