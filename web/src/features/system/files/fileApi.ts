import { http } from '@/app/http';

/** 后端文件元数据 DTO（与 Admin.Server.Features.System.Files.FileDto 对齐） */
export interface FileDto {
  id: string;
  name: string;
  ext: string;
  size: number | string;
  sha256: string;
  storageKey: string;
  contentType: string;
  uploadedBy: string;
  createdAt: string;
  fieldCode?: string | null;
}

/** 文件与业务记录绑定关系 DTO */
export interface FileBindDto {
  id: string;
  fileId: string;
  bizType: string;
  bizId: string;
  fieldCode?: string | null;
}

/** 文件绑定业务请求 */
export interface FileBindRequest {
  fileId?: string | number;
  fileIds?: Array<string | number>;
  bizType: string;
  bizId: string | number;
  fieldCode?: string;
}

/** 触发浏览器 Blob 文件保存 */
function triggerFileBlobDownload(blob: Blob, fileName: string): void {
  if (typeof window === 'undefined' || typeof document === 'undefined') {
    return;
  }
  const url = URL.createObjectURL(blob);
  try {
    const link = document.createElement('a');
    link.href = url;
    link.download = fileName;
    link.style.display = 'none';
    document.body.appendChild(link);
    link.click();
    document.body.removeChild(link);
  } finally {
    URL.revokeObjectURL(url);
  }
}

/** 上传单个文件（multipart/form-data，不手动设置 Content-Type 以保留 boundary） */
export function uploadFile(file: File): Promise<FileDto> {
  const formData = new FormData();
  formData.append('file', file);
  return http.post<FileDto>('/files/upload', formData);
}

/** 将已上传文件绑定到业务单据 */
export function bindFiles(request: FileBindRequest): Promise<FileBindDto[]> {
  return http.post<FileBindDto[]>('/files/bind', request);
}

/** 按业务类型、业务记录 ID（及可选字段编码）查询已绑定文件列表 */
export function getFilesByBiz(
  bizType: string,
  bizId: string | number,
  fieldCode?: string,
): Promise<FileDto[]> {
  return http.get<FileDto[]>('/files/by-biz', {
    params: {
      bizType,
      bizId,
      ...(fieldCode ? { fieldCode } : {}),
    },
  });
}

/** 带鉴权下载文件并触发浏览器保存 */
export async function downloadFile(
  id: string | number,
  fileName?: string,
): Promise<Blob> {
  const blob = await http.get<Blob>(
    `/files/${encodeURIComponent(String(id))}/download`,
    { responseType: 'blob' },
  );
  triggerFileBlobDownload(blob, fileName?.trim() || `file-${id}`);
  return blob;
}

/** 删除指定文件 */
export function deleteFile(id: string | number): Promise<void> {
  return http.delete<void>(`/files/${encodeURIComponent(String(id))}`);
}

/** 文件中心接口客户端 */
export const fileApi = {
  uploadFile,
  bindFiles,
  getFilesByBiz,
  downloadFile,
  deleteFile,
};
