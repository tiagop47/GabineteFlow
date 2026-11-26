/** Anonymous pages served by the public booking address. Kept in one place so auth redirects and
 * the PWA gating cannot drift apart. */
export function isPublicPageRoute(path: string): boolean {
  return path === '/lojas' || path.startsWith('/g/') || path.startsWith('/marcar/');
}
