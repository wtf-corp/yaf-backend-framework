# ADR-0043 — AWS adapters after the first release

> **Status** Proposed
> **Date** 2026-12
> **Deciders** maintainers
> **Supersedes** in part: 0012 decision 11 and its CI matrix's SNS/SQS rows; in 0003, 0006, 0011, 0018 and 0019 the parts that put an AWS adapter or LocalStack into the first release (Decision, item 6)

## Context

The first release was to ship one real adapter of each kind, and for messaging, object storage and keys that adapter was AWS: ADR-0012 decision 11 names RabbitMQ and AWS SNS + SQS as the first release's brokers, ADR-0003 and ADR-0006 list `YAF.Messaging.AwsSqs`, `YAF.Storage.AwsS3` and `YAF.Cryptography.AwsKms` among its adapters, ADR-0011 an AWS KMS key provider "in 1.0", and ADR-0019 decision 4 makes LocalStack the opt-in AWS provider of the development host. `spec/01-repository-and-packages.md` §2.2 also lists `YAF.Persistence.EfCore.PostgreSql.AwsRds` as an adapter of the first release, though no milestone of `spec/18-build-plan.md` §2 builds it.

LocalStack needs an account token. So the AWS conformance, end-to-end and template jobs run only where that secret is present, are reported as skipped elsewhere (forks included), and a release must check that they ran (ADR-0018, ADR-0019). Two local setups, RabbitMQ with a storage emulator and LocalStack, are kept working.

On 2026-12-09 the owner split M7 into two plans, core messaging (plan 0027) and the broker adapters (plan 0028), and answered Q8 of plan 0027 with a new scope: "i rethought this - let's do rabbit for 1.0, and aws anbd azure post 1.0". Asked whether `YAF.Storage.AwsS3`, `YAF.Cryptography.AwsKms` and the Aspire-hosted AWS tests move too, the owner answered: "aws after 1.0". An earlier note of the same day that put Azure Service Bus into plan 0028 was withdrawn by that answer (`specs/0027-messaging-core/plan.md`, decision log).

## Drivers

- The scope of 1.0 is what the maintainers decided to build and verify for it.
- Each contract is still proven by two implementations in 1.0: the in-memory or built-in one and a real one.
- A package moved after 1.0 comes later as an addition, without a breaking change.
- The default run of the sample and of a generated solution needs no account (ADR-0019), and a release does not hang on a third-party secret.

## Options considered

1. **Keep AWS in 1.0, as ADR-0012 decision 11 says** — three AWS adapters, LocalStack in the development host and CI rows that need its token. Not chosen: the owner decided otherwise.
2. **Move only the SNS/SQS transport after 1.0; keep `YAF.Storage.AwsS3` and `YAF.Cryptography.AwsKms`** — the key provider and the object store would have a real adapter in 1.0. Not chosen: the owner, asked about these two, answered "aws after 1.0"; LocalStack and its token would stay for them alone.
3. **Put Azure Service Bus into 1.0 in place of AWS** — the withdrawn note. Not chosen: the owner withdrew it; Azure stays after 1.0.
4. **Ship RabbitMQ as the one real broker; move every AWS adapter and LocalStack after 1.0, beside Azure** — chosen. It is the owner's answer, and RabbitMQ with the in-memory transport still proves the transport contract twice.

## Decision

1. The first release ships two transports: in-memory (in `YAF.Infrastructure`) and RabbitMQ (`YAF.Messaging.RabbitMq`).
2. These come after 1.0, each as an added package through its own spec, plan and tickets, and are listed in `spec/18-build-plan.md` §6 beside the Azure adapters:
   - `YAF.Messaging.AwsSqs`, with the LocalStack resource of `YAF.Aspire.Hosting`, the AppHost parameter `UseLocalStack`, the template option `--aws` and the CI rows that need the LocalStack token;
   - `YAF.Storage.AwsS3`;
   - `YAF.Cryptography.AwsKms`, with the KMS wrap of subject keys that `18` §2 had handed from M6 to M7;
   - `YAF.Persistence.EfCore.PostgreSql.AwsRds`;
   - the configuration sections `Messaging:AwsSqs`, `Storage:AwsS3` and `Aws:LocalStack`.
3. The transport, object-store and key-provider contracts and the conformance suites stay in the first release, so that each of these is an addition. The specification's sections that describe the AWS adapters stay, marked as a later release, as `spec/06-messaging.md` §6.1 marks Azure Service Bus.
4. In 1.0 subject keys are wrapped with the key ring and keys come from configuration or a secret store, as M6 built them.
5. Azure Service Bus, Azure Blob and Azure Key Vault stay after 1.0, unchanged.
6. Superseded in part, each only where it puts an item of 2 into the first release:
   - ADR-0012: decision 11 ("AWS SNS + SQS" in the first release) and, in its Enforcement, the CI matrix's SNS/SQS rows;
   - ADR-0003: "RabbitMQ and AWS SNS/SQS for messaging, AWS for object and key storage" in the first release, and "SQS/SNS" in the optional adapters of the in-process transport;
   - ADR-0006: `YAF.Messaging.AwsSqs`, `YAF.Storage.AwsS3` and `YAF.Cryptography.AwsKms` in the adapter packages; they join its list "Planned for a later release";
   - ADR-0011: "an AWS KMS adapter in 1.0";
   - ADR-0018: the consequence that the SNS/SQS jobs need the LocalStack token and that a release requires that they ran;
   - ADR-0019: decision 4 (LocalStack opt-in) and the driver, consequences, enforcement row and guidance line about LocalStack and AWS. They apply again when `YAF.Messaging.AwsSqs` comes.

   ADR-0004 and ADR-0005 name tenet `S3` ("fail at startup"), not Amazon S3; nothing of them is superseded.

## Consequences

- One real broker to build, document and keep green for 1.0. No 1.0 CI row needs the LocalStack token, so no release check depends on a secret that forks do not have, and the development host has one setup.
- A team that deploys to AWS has no YAF adapter in 1.0: it writes its own transport against the conformance suite, or waits for the later release.
- 1.0 has no KMS-backed key provider; keys come from configuration or a secret store. Whether 1.0 needs another key provider is not decided here.
- The claim check has no object-store adapter in 1.0. Whether it ships in 1.0, and so whether the object-storage emulator of the default AppHost (`spec/14-dev-host-and-templates.md` §1) has anything to serve, is an open question of plan 0028.
- In 1.0 the transport contract meets no broker with SNS/SQS's limits (attribute count, structured mode, the 15-minute delay, visibility timeouts). A gap that only SQS shows is found when its adapter comes and is closed as an addition.
- The specification describes packages that are not built yet. Each such section is marked as a later release, and readers must check `18` §6 before building what a section describes.

## Enforcement

- `spec/18-build-plan.md` §1 rule 11 and §3: nothing of §6 is built, and no package, option or sample code exists for it. The human owner checks this at each milestone's exit (§1 rule 5).
- An AWS package or SDK needs a pin in `Directory.Packages.props`, a guard file: such a pull request is tier high and waits for a human maintainer (ADR-0029, ADR-0034).
- No test checks that an AWS package is absent. Beyond the two points above, this decision is kept by review.

## Guidance for agents

- Do not create `YAF.Messaging.AwsSqs`, `YAF.Storage.AwsS3`, `YAF.Cryptography.AwsKms`, `YAF.Persistence.EfCore.PostgreSql.AwsRds`, a LocalStack resource, `UseLocalStack`, `--aws` or an `Aws:*` key in a milestone of the initial build.
- When a section of the specification describes an AWS adapter, read `18` §6 first; a section marked as a later release is not built now.
- Keep the transport, object-store and key-provider contracts free of AWS types, so the adapters stay additions.
- Do not move Azure Service Bus into 1.0 on the strength of this record.
- If a ticket seems to need an AWS package, stop and ask.

## Related

- ADR-0012 — messaging; decision 11 superseded in part
- ADR-0003, ADR-0006, ADR-0011, ADR-0018, ADR-0019 — superseded in part as Decision item 6 says
- ADR-0029, ADR-0034 — risk tiers and guard files
- `spec/18-build-plan.md` §2 and §6; `spec/01-repository-and-packages.md` §2.2–2.3; `spec/06-messaging.md` §6.1 and §8; `spec/14-dev-host-and-templates.md` §1
- `specs/0027-messaging-core/plan.md` — the owner's answer to Q8, deviation 2, T65
