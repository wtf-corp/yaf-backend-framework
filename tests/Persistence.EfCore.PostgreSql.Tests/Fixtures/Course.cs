using YAF.Core.Classification;
using YAF.Domain;
using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;
using YAF.Testing;

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

// The aggregate of the test model: a member of every type a memento may have (02 §5), each also in its nullable form, and a child
// collection. A new course has fixed values and nulls; a test that needs other values restores a course from a CourseData. Every change
// raises CourseChanged.
internal sealed class Course : AggregateRoot<CourseId, Course, Course.IMemento>, IOriginator<Course, Course.IMemento>
{
    private static readonly Currency s_euro = Currency.FromCode("EUR").Value;
    private static readonly DateTimeOffset s_start = new(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly List<Lesson> _lessons = [];
    private string _title = string.Empty;
    private int _capacity;
    private int? _waitlist;
    private TrackId _track;
    private TrackId? _previousTrack;
    private CourseStatus _status;
    private CourseStatus? _previousStatus;
    private CourseFormat _format = CourseFormat.Lecture;
    private CourseFormat? _alternativeFormat;
    private Currency _currency = s_euro;
    private Currency? _settlementCurrency;
    private EmailAddress _contact = EmailAddress.Create(SyntheticData.Email(1, "course")).Value;
    private EmailAddress? _deputyContact;
    private Percentage _discount = Percentage.Create(0).Value;
    private Percentage? _earlyDiscount;
    private Money _price = new(0, s_euro);
    private Money? _deposit;
    private Period _schedule = Period.Create(s_start, s_start.AddHours(1)).Value;
    private Period? _rehearsal;
    private DateRange _enrolment = DateRange.Create(new(2026, 1, 1), new(2026, 1, 31)).Value;
    private DateRange? _holiday;

    private Course(CourseId id)
        : base(id)
    {
    }

    [NoDataSubject("a course's contacts are a test fixture's synthetic addresses, not one person's data")]
    internal interface IMemento : IAggregateMemento
    {
        [PublicData]
        string Title { get; set; }
        int Capacity { get; set; }
        int? Waitlist { get; set; }
        TrackId Track { get; set; }
        TrackId? PreviousTrack { get; set; }
        CourseStatus Status { get; set; }
        CourseStatus? PreviousStatus { get; set; }
        CourseFormat Format { get; set; }
        CourseFormat? AlternativeFormat { get; set; }
        Currency Currency { get; set; }
        Currency? SettlementCurrency { get; set; }
        [StoredInClear("the test model keeps testing the converter of the plain EmailAddress column")]
        EmailAddress Contact { get; set; }
        [StoredInClear("the test model keeps testing the converter of the plain nullable EmailAddress column")]
        EmailAddress? DeputyContact { get; set; }
        Percentage Discount { get; set; }
        Percentage? EarlyDiscount { get; set; }
        Money Price { get; set; }
        Money? Deposit { get; set; }
        Period Schedule { get; set; }
        Period? Rehearsal { get; set; }
        DateRange Enrolment { get; set; }
        DateRange? Holiday { get; set; }
        IList<Lesson.IMemento> Lessons { get; }
        Lesson.IMemento NewLesson();
    }

    public static Course Create(CourseId id, string title) => new(id) { _title = title, _track = TrackId.New() };

    public static Course Restore(IMemento memento)
    {
        var course = new Course(CourseId.From(memento.Id));
        course.RestoreFrom(memento);
        return course;
    }

    public void Rename(string title)
    {
        _title = title;
        Raise(new CourseChanged(Id));
    }

    public void AddLesson(LessonId lessonId, string topic)
    {
        _lessons.Add(Lesson.Create(lessonId, topic));
        Raise(new CourseChanged(Id));
    }

    public void RenameLesson(LessonId lessonId, string topic)
    {
        _lessons.Single(lesson => lesson.Id == lessonId).Rename(topic);
        Raise(new CourseChanged(Id));
    }

    protected override void SnapshotCore(IMemento memento)
    {
        memento.Title = _title;
        memento.Capacity = _capacity;
        memento.Waitlist = _waitlist;
        memento.Track = _track;
        memento.PreviousTrack = _previousTrack;
        memento.Status = _status;
        memento.PreviousStatus = _previousStatus;
        memento.Format = _format;
        memento.AlternativeFormat = _alternativeFormat;
        memento.Currency = _currency;
        memento.SettlementCurrency = _settlementCurrency;
        memento.Contact = _contact;
        memento.DeputyContact = _deputyContact;
        memento.Discount = _discount;
        memento.EarlyDiscount = _earlyDiscount;
        memento.Price = _price;
        memento.Deposit = _deposit;
        memento.Schedule = _schedule;
        memento.Rehearsal = _rehearsal;
        memento.Enrolment = _enrolment;
        memento.Holiday = _holiday;
        MementoCollections.Sync(memento.Lessons, _lessons, memento.NewLesson);
    }

    protected override void RestoreCore(IMemento memento)
    {
        _title = memento.Title;
        _capacity = memento.Capacity;
        _waitlist = memento.Waitlist;
        _track = memento.Track;
        _previousTrack = memento.PreviousTrack;
        _status = memento.Status;
        _previousStatus = memento.PreviousStatus;
        _format = memento.Format;
        _alternativeFormat = memento.AlternativeFormat;
        _currency = memento.Currency;
        _settlementCurrency = memento.SettlementCurrency;
        _contact = memento.Contact;
        _deputyContact = memento.DeputyContact;
        _discount = memento.Discount;
        _earlyDiscount = memento.EarlyDiscount;
        _price = memento.Price;
        _deposit = memento.Deposit;
        _schedule = memento.Schedule;
        _rehearsal = memento.Rehearsal;
        _enrolment = memento.Enrolment;
        _holiday = memento.Holiday;
        _lessons.AddRange(memento.Lessons.Select(Lesson.Restore));
    }
}
