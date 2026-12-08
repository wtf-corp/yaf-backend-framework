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
| Published | The status of a session the organiser has published; it is on the programme. Only a draft can be published, and only once. | `SessionStatus.Published` |
| Publish | What the organiser does to put a draft session on the programme. | `Session.Publish()` |
| Session created | The event raised when a draft session is created. | `SessionCreated` |
| Session published | The event raised when a draft session is published. | `SessionPublished` |
