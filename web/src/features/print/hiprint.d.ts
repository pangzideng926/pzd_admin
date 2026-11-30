declare module 'hiprint' {
  import type { HiprintNamespace } from './hiprintLoader';

  export const hiprint: HiprintNamespace;
  export const defaultElementTypeProvider: new () => unknown;
  export const disAutoConnect: () => void;
  export const autoConnect: (cb?: (status: boolean, msg?: string) => void) => void;
}

declare module 'hiprint/dist/print-lock.css';

declare module 'jquery' {
  const jQuery: ((selector: unknown) => unknown) & {
    fn?: unknown;
  };
  export default jQuery;
}
