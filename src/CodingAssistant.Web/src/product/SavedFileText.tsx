import type { Run } from './engineeringModel';

/** Generated source is always inert React text, never rendered or executed. */
export function SavedFileText({ file }: { file: Run['files'][number] }) {
  return (
    <>
      <p>{file.purpose}</p>
      <p className="digest">{file.sha256}</p>
      <p className="muted">
        Last work item: {file.lastWorkItemId} · {file.updatedUtc}
      </p>
      <pre className="source-code">
        <code>{file.content}</code>
      </pre>
    </>
  );
}
