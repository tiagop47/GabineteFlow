/** Visual lanes also retain cancelled appointments and DST repetitions without hiding a newer booking. */
export function arrangeAgendaEntries<T extends { column: number; row: number; span: number }>(
  entries: T[],
): (T & { lane: number; lanes: number })[] {
  const result: (T & { lane: number; lanes: number })[] = [];
  for (const column of new Set(entries.map((entry) => entry.column))) {
    const sorted = entries
      .filter((entry) => entry.column === column)
      .sort((a, b) => a.row - b.row || b.span - a.span);
    let cluster: (T & { lane: number; lanes: number })[] = [];
    let clusterEnd = 0;
    let laneEnds: number[] = [];
    const flush = () => {
      for (const entry of cluster) entry.lanes = laneEnds.length;
      result.push(...cluster);
      cluster = [];
      laneEnds = [];
    };
    for (const entry of sorted) {
      if (entry.row >= clusterEnd) flush();
      let lane = laneEnds.findIndex((end) => end <= entry.row);
      if (lane < 0) lane = laneEnds.length;
      laneEnds[lane] = entry.row + entry.span;
      clusterEnd = Math.max(clusterEnd, entry.row + entry.span);
      cluster.push({ ...entry, lane, lanes: 1 });
    }
    flush();
  }
  return result;
}

/** Share of a column kept for cancelled appointments, so the time they held stays bookable beside them. */
export const CANCELLED_RAIL = 40;

/**
 * Horizontal place of each entry inside its column, in percent. A cancelled appointment frees its time: it is
 * kept on a rail at the right edge (still visible and openable) and never covers the slot under it. Active
 * appointments share the rest of the column only where a cancelled one overlaps their group.
 */
export function placeAgendaEntries<
  T extends { column: number; row: number; span: number; cancelled: boolean },
>(entries: T[]): (T & { left: number; width: number; grouped?: T[] })[] {
  const overlap = (a: T, b: T) =>
    a.column === b.column && a.row < b.row + b.span && b.row < a.row + a.span;
  const cancelled = entries.filter((entry) => entry.cancelled);
  const active = arrangeAgendaEntries(entries.filter((entry) => !entry.cancelled));
  // Appointments side by side must agree on the room they share, or they would cover each other.
  const narrowed = new Set<object>(
    active.filter((entry) => cancelled.some((other) => overlap(entry, other))),
  );
  for (let grew = true; grew;) {
    grew = false;
    for (const entry of active)
      if (
        !narrowed.has(entry) &&
        active.some((other) => narrowed.has(other) && overlap(entry, other))
      ) {
        narrowed.add(entry);
        grew = true;
      }
  }
  const rail: (T & { left: number; width: number; grouped?: T[] })[] = [];
  let cluster: T[] = [];
  const flush = () => {
    if (cluster.length > 2) {
      const first = cluster[0];
      rail.push({
        ...first,
        span: Math.max(...cluster.map((entry) => entry.row + entry.span)) - first.row,
        left: 100 - CANCELLED_RAIL,
        width: CANCELLED_RAIL,
        grouped: cluster,
      });
    } else {
      rail.push(
        ...arrangeAgendaEntries(cluster).map((entry) => ({
          ...entry,
          left: 100 - CANCELLED_RAIL + (entry.lane * CANCELLED_RAIL) / entry.lanes,
          width: CANCELLED_RAIL / entry.lanes,
        })),
      );
    }
    cluster = [];
  };
  for (const entry of [...cancelled].sort((a, b) => a.column - b.column || a.row - b.row)) {
    if (cluster.length && !cluster.some((other) => overlap(entry, other))) flush();
    cluster.push(entry);
  }
  flush();
  return [
    ...active.map((entry) => {
      const room = narrowed.has(entry) ? 100 - CANCELLED_RAIL : 100;
      return { ...entry, left: (entry.lane * room) / entry.lanes, width: room / entry.lanes };
    }),
    ...rail,
  ];
}
