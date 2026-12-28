import { dayRange } from '../../core/clinic-time';
import { Appointment, Practitioner, User } from '../../core/models';
import { placeAgendaEntries } from './agenda-layout';

export function buildAgendaResources(options: {
  hasError: boolean;
  practitioners: readonly Practitioner[];
  appointments: readonly Appointment[];
  canReadBoard: boolean;
  ownAgendaOnly: boolean;
  user: User | null;
  selectedPractitioner: string;
}): Practitioner[] {
  if (options.hasError) return [];
  const all = new Map(options.practitioners.filter((p) => p.active).map((p) => [p.id, p]));
  // A profile that takes no bookings still gets its column while it has appointments; the board tells why
  // (inactive, or nobody in the team owns it), so the known entry is kept instead of a bare one.
  const known = new Map(options.practitioners.map((p) => [p.id, p]));
  for (const appointment of options.appointments) {
    if (!all.has(appointment.practitionerId)) {
      all.set(
        appointment.practitionerId,
        known.get(appointment.practitionerId) ?? {
          id: appointment.practitionerId,
          name: appointment.practitionerName,
          active: false,
        },
      );
    }
  }
  if (!options.canReadBoard && options.user?.practitionerId) {
    const id = options.user.practitionerId;
    if (!all.has(id)) all.set(id, { id, name: options.user.name, active: true });
  }
  return [...all.values()].filter((p) =>
    !options.canReadBoard && options.ownAgendaOnly
      ? p.id === options.user?.practitionerId
      : !options.selectedPractitioner || p.id === options.selectedPractitioner,
  );
}

export function computeAgendaDayLoad(
  appointments: readonly Appointment[],
  date: string,
  timeZone: string,
): Map<string, number> {
  const range = dayRange(date, 1, timeZone);
  const from = Date.parse(range.from);
  const to = Date.parse(range.to);
  const load = new Map<string, number>();
  for (const a of appointments) {
    if (a.status !== 'Cancelled' && Date.parse(a.startsAt) < to && Date.parse(a.endsAt) > from) {
      load.set(a.practitionerId, (load.get(a.practitionerId) ?? 0) + 1);
    }
  }
  return load;
}

export function buildAgendaResourceGrid(options: {
  date: string;
  timeZone: string;
  appointments: readonly Appointment[];
  availableResources: readonly Practitioner[];
  narrowGrid: boolean;
  activeMobilePractitioner: string | undefined;
  localMinute: (instant: string) => number;
}) {
  const range = dayRange(options.date, 1, options.timeZone);
  const from = Date.parse(range.from);
  const to = Date.parse(range.to);
  const entries = options.appointments.filter(
    (a) => Date.parse(a.startsAt) < to && Date.parse(a.endsAt) > from,
  );
  const startMinute = (a: Appointment) =>
    Date.parse(a.startsAt) < from ? 0 : options.localMinute(a.startsAt);
  const endMinute = (a: Appointment) =>
    Date.parse(a.endsAt) >= to ? 1440 : options.localMinute(a.endsAt);
  const first = 0;
  const last = 1440;
  const slots = Array.from({ length: (last - first) / 15 }, (_, index) => first + index * 15);
  const resources = options.narrowGrid
    ? options.availableResources.filter((person) => person.id === options.activeMobilePractitioner)
    : [...options.availableResources];
  return {
    slots,
    resources,
    entries: placeAgendaEntries(
      entries
        .map((a) => ({
          appointment: a,
          cancelled: a.status === 'Cancelled',
          column: resources.findIndex((p) => p.id === a.practitionerId) + 2,
          row: Math.floor((startMinute(a) - first) / 15) + 2,
          span: Math.max(
            1,
            Math.ceil((endMinute(a) - first) / 15) - Math.floor((startMinute(a) - first) / 15),
          ),
        }))
        .filter((entry) => entry.column >= 2),
    ),
  };
}
