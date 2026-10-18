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
