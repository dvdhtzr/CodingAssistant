// Advisory extraction only. No wildcard, traversal, URL, hidden path or
// executable authority; the owner must explicitly approve exact paths.
export function suggestRepairPaths(texts: readonly string[]): string[] {
  const found = new Map<string,string>();
  const ambiguous = new Set<string>();
  // Recognized source/document extensions; conservative, no bare guessed names.
  const token = /(?:^|[\s`"'(])([A-Za-z0-9_-][A-Za-z0-9_.-]*(?:\/[A-Za-z0-9_-][A-Za-z0-9_.-]*)*\.(?:html?|css|js|mjs|cjs|jsx|ts|tsx|cs|csproj|sln|py|json|md|xml|sql|razor|cshtml|vue|svelte|go|rs|java|kt|txt))(?=$|[\s`"'),;:!?]|\.(?:\s|$))/gi;
  for (const text of texts) {
    for (const match of text.matchAll(token)) {
      const path=match[1];
      if(path.length>180||path.split('/').some(part=>part==='.'||part==='..'||part.endsWith('.')))continue;
      const key=path.toLowerCase();
      const previous=found.get(key);
      if(previous&&previous!==path)ambiguous.add(key);
      else found.set(key,path);
    }
  }
  const paths=[...found].filter(([key])=>!ambiguous.has(key)).map(([,path])=>path);
  // Do not silently truncate a larger proposed scope.
  return paths.length<=12?paths:[];
}
