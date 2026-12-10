# Registrations — ubiquitous language

The words of the Registrations context, as the code uses them. A term added to the code is added here in the same change (`samples/AGENTS.md`, rule 4).

| Term | Meaning | In the code |
|---|---|---|
| Organiser | The organisation that runs conferences; the attendees it registers are its own. Each organiser is a tenant. | the tenant of the execution context |
| Attendee | A person who comes to the organiser's conferences, with an email address, a given name, a family name and, if they give one, a dietary note. The attendee is the data subject of these personal data. | `Attendee` |
| Attendee id | The identity of an attendee, assigned when the attendee is registered and never changed. | `AttendeeId` |
| Register an attendee | What the organiser does to record a new attendee. The given name and the family name must not be blank. | `Attendee.Register(...)` |
| Email address | Where the organiser reaches the attendee. Found by an exact match only. | `Attendee.Email` (`EmailAddress`) |
| Given name | The attendee's first name. | `Attendee.GivenName` |
| Family name | The attendee's surname, by which the list of attendees is sorted. | `Attendee.FamilyName` |
| Dietary note | What the attendee says about their diet. It may reveal health data, so it is sensitive. | `Attendee.DietaryNote` |
