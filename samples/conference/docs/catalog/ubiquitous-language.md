# Catalog — ubiquitous language

The words of the Catalog context, as the code uses them. A term added to the code is added here in the same change (`samples/AGENTS.md`, rule 4).

| Term | Meaning | In the code |
|---|---|---|
| Organiser | The organisation that runs conferences and publishes their sessions. Each organiser is a tenant. | the tenant of the execution context |
| Session | Something on a conference's programme that people register for: a talk or a workshop. Created as a draft. | `Session` |
| Session id | The identity of a session, assigned when the session is created and never changed. | `SessionId` |
| Title | The name of a session as the published programme shows it. Never blank; at most 200 characters. | `Session.Title` |
| Capacity | How many attendees fit into a session. At least one; a new session takes at most 10 000. | `Session.Capacity` |
| Format | The kind of session, with how many speakers it takes: **talk** (code `talk`, at most two speakers) or **workshop** (code `workshop`, at most four). | `SessionFormat` |
| Speaker | A person who presents a session, with an email address, a given name and a family name. Part of its session, which holds at most as many as its format allows and no two with the same email address. The speaker is the data subject of these personal data. | `Speaker` |
| Speaker id | The identity of a speaker, assigned when the speaker is created and never changed. | `SpeakerId` |
| Add a speaker | What the organiser does to put a speaker on a session. | `Session.AddSpeaker(...)` |
| Price | What a ticket for the session costs: an amount, not negative, in an ISO 4217 currency. | `Session.Price` (`Money`) |
| Schedule | When a session takes place, from its start to its end. A session may have none yet. | `Session.Schedule` (`Period`) |
| Status | Where a session is in its lifecycle. | `SessionStatus` |
| Draft | The status of a session the organiser has created and not yet published. Every session starts as a draft. | `SessionStatus.Draft` |
| Published | The status of a session the organiser has published; it is on the programme and open for registration. Only a draft can be published, and only once. | `SessionStatus.Published` |
| Cancelled | The status of a published session the organiser has cancelled. It takes no more registrations. The seats it holds stay reserved: nothing asks for their release, and since the session takes no registrations, they have no effect. | `SessionStatus.Cancelled` |
| Closed | The status of a published session whose schedule has ended, closed by the service. It takes no more registrations. | `SessionStatus.Closed` |
| Publish | What the organiser does to put a draft session on the programme. | `Session.Publish()` |
| Cancel a session | What the organiser does to call off a published session. Only a published session can be cancelled. | `Session.Cancel()` |
| Close a session | What the service does, on a schedule, to a published session whose schedule has ended. | `Session.Close(...)`, the cron job `catalog.close-finished-sessions` |
| Finished session | A published session with a schedule that has ended: one the service may close. | `FinishedSessions` |
| Seat | A place in a session reserved for one registration. Part of its session, which holds at most as many seats as its capacity. | `Seat` |
| Seat id | The identity of a seat, assigned by its session when the seat is reserved and never changed. | `SeatId` |
| Registration id | The identity of the registration a seat is reserved for. The registration itself belongs to Registrations. | `RegistrationId` |
| Reservation | Taking a seat in a published session for a registration, when Registrations asks for one. It is refused when the session is unknown (`catalog.session.not_found`) or not published (`catalog.session.not_open`) or every seat is taken (`catalog.session.seat_limit_exceeded`). A registration that has a seat keeps it. | `Session.ReserveSeat(...)` |
| Release | Freeing the seat of a registration, so that another registration can take it, when Registrations asks. A registration without a seat has nothing to release. | `Session.ReleaseSeat(...)` |
| Reminder | The notice to the people of a session that it starts soon, due a day before it starts and moved out of the quiet hours. A session published less than a day before it starts gets it at once, or when the quiet hours end. A session without a schedule gets none, nor does one whose reminder would not be due before it starts, nor one no longer published when it is due. | the job `catalog.send-session-reminder`, `ISessionReminders` |
| Quiet hours | The window of the day, on the wall clock of the configured time zone, in which no reminder is due (22:00 to 07:00 in the sample): a reminder that would fall in it waits until it ends. | `QuietHours` (configuration section `QuietHours`) |
| Session created | The event raised when a draft session is created. | `SessionCreated` |
| Session published | The event raised when a draft session is published. | `SessionPublished` |
| Session cancelled | The event raised when a published session is cancelled. | `SessionCancelled` |
