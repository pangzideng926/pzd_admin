import { useEffect, useRef, type RefObject } from 'react';
import { useSearchParams } from 'react-router-dom';

/** 首页扫单号跳转带来的 ?docNo= ，交给当前页的扫码处理函数选中单据。 */
export function useOpenQueriedDoc(
  handlerRef: RefObject<(value: string) => Promise<void> | void>,
) {
  const [params] = useSearchParams();
  const opened = useRef<string | null>(null);
  useEffect(() => {
    const docNo = params.get('docNo');
    if (!docNo || opened.current === docNo) {
      return;
    }
    opened.current = docNo;
    void handlerRef.current(docNo);
  }, [handlerRef, params]);
}
