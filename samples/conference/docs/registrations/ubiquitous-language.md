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
| Registration | An attendee's registration for a session Catalog has published. It waits for a seat, and its status says where it is. | `Registration` |
| Registration id | The identity of a registration, assigned when it is submitted and never changed. | `RegistrationId` |
| Submit a registration | What the organiser does to register an attendee for a session. The attendee and the session's summary must be known. | `Registration.Submit(...)` |
| Status | Where a registration is in its lifecycle. | `RegistrationStatus`, `Registration.Lifecycle` |
| Pending | The status of a submitted registration whose seat is not yet reserved. Every registration starts pending. | `RegistrationStatus.Pending` |
| Confirmed | The status of a registration whose seat Catalog has reserved. It can still be cancelled. | `RegistrationStatus.Confirmed` |
| Rejected | The status of a registration for which Catalog reserved no seat. Final. | `RegistrationStatus.Rejected` |
| Cancelled | The status of a registration called off while pending or confirmed. Final. | `RegistrationStatus.Cancelled` |
| Reason | The code of why a registration was rejected or cancelled: Catalog's error code for a refused seat, `registrations.registration.timed_out`, or `registrations.registration.session_cancelled`. | `Registration.Reason` |
| Reservation | Catalog taking a seat in the session for the registration. Registrations asks for it when the registration is submitted and waits 10 minutes for the answer. | `ReserveSeatRequestedV1`, `SeatReservedV1`, `SeatReservationRejectedV1` |
| Release | Catalog freeing the seat of a registration. Registrations asks for it when no answer to the reservation came in time, in case a seat was reserved after all. | `ReleaseSeatRequestedV1` |
| Cancellation | Calling off a registration: when the reservation got no answer in time, or when its session was cancelled, one registration at a time. A registration cancelled because no answer came in time has its seat released, if one was reserved, since Registrations asks for the release. One cancelled because its session was cancelled keeps its seat: nothing asks for its release, and the cancelled session takes no registrations. | `Registration.Cancel(...)`, the job `registrations.cancel-registrations-for-session` |
| Registration process | What takes a submitted registration through its reservation: it confirms, rejects or, after 10 minutes without an answer, cancels the registration. | `RegistrationProcess` (`registrations.registration-process`) |
| Registration submitted | The event raised when a registration is submitted. | `RegistrationSubmitted` |
