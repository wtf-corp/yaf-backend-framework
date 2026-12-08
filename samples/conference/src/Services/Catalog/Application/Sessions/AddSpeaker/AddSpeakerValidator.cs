using YAF.Application.Validation;
using YAF.Core.Results;
using YAF.Domain.ValueObjects;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.AddSpeaker;

/// <summary>Checks the shape of <see cref="AddSpeakerCommand"/>; the session itself checks its speakers.</summary>
internal sealed class AddSpeakerValidator : Validator<AddSpeakerCommand>
{
    // The longest names, in characters, as the store keeps them: the clear length of the encrypted given name, from which the store
    // derives the length of its ciphertext column, and the length of the family name's column, which is in clear.
    private const int GivenNameMaxLength = 100;
    private const int FamilyNameMaxLength = 100;

    #region validator
    public AddSpeakerValidator()
    {
        Rule(x => x.Email).Must(email => email is not null && EmailAddress.Create(email).IsSuccess, ValueObjectErrors.InvalidEmailAddress);
        Rule(x => x.GivenName).NotEmpty(Errors.GivenNameRequired).MaxLength(GivenNameMaxLength, Errors.GivenNameTooLong);
        Rule(x => x.FamilyName).NotEmpty(Errors.FamilyNameRequired).MaxLength(FamilyNameMaxLength, Errors.FamilyNameTooLong);
    }
    #endregion

    /// <summary>The errors of the input of <see cref="AddSpeakerCommand"/>.</summary>
    internal sealed class Errors : IErrorCatalog
    {
        /// <summary>The given name is missing, empty or blank.</summary>
        public static readonly ErrorDescriptor GivenNameRequired = Error.Validation("A speaker needs a given name.");

        /// <summary>The given name is longer than <c>{MaxLength}</c> characters.</summary>
        public static readonly ErrorDescriptor GivenNameTooLong = Error.Validation("A speaker's given name has at most {MaxLength} characters.");

        /// <summary>The family name is missing, empty or blank.</summary>
        public static readonly ErrorDescriptor FamilyNameRequired = Error.Validation("A speaker needs a family name.");

        /// <summary>The family name is longer than <c>{MaxLength}</c> characters.</summary>
        public static readonly ErrorDescriptor FamilyNameTooLong = Error.Validation("A speaker's family name has at most {MaxLength} characters.");

        private Errors()
        {
        }
    }
}
