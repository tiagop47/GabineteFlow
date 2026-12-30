/** Anonymous and isolated tablet pages served outside the authenticated shell. Kept in one place so
 * auth redirects, crash handling and PWA gating cannot drift apart. */
export function isPublicPageRoute(path: string): boolean {
  return (
    path === '/lojas' ||
    path.startsWith('/g/') ||
    path.startsWith('/marcar/') ||
    path.startsWith('/confirmar/') ||
    path.startsWith('/vaga/') ||
    path === '/assinar' ||
    path.startsWith('/assinar/')
  );
}
