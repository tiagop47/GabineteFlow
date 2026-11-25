const technicalIdPattern =
  /^(?:[0-9A-Z]{13}:[0-9A-F]{8}|[0-9a-f]{32}|[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}|00-[0-9a-f]{32}-[0-9a-f]{16}-[0-9a-f]{2})$/i;

export function isTechnicalId(value: unknown): value is string {
  return typeof value === 'string' && technicalIdPattern.test(value);
}
