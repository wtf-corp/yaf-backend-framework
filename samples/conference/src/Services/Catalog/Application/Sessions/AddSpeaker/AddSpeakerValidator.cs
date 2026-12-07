using YAF.Application.Validation;
using YAF.Domain.ValueObjects;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.AddSpeaker;

/// <summary>Checks the shape of <see cref="AddSpeakerCommand"/>; the session itself checks its speakers.</summary>
internal sealed class AddSpeakerValidator : Validator<AddSpeakerCommand>
{
    #region validator
    public AddSpeakerValidator() =>
        Rule(x => x.Email).Must(email => email is not null && EmailAddress.Create(email).IsSuccess, ValueObjectErrors.InvalidEmailAddress);
    #endregion
}
