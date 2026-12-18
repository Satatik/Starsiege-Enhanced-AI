"""Source spans for legacy mission functions; ignore comments/quoted braces."""
import re
from dataclasses import dataclass


def mask(text):
    pattern = r'"(?:\\.|[^"\\])*"|//[^\r\n]*|/\*[\s\S]*?\*/'
    return re.sub(pattern, lambda m: ''.join('\n' if c == '\n' else ' ' for c in m[0]), text)


@dataclass
class Function:
    name: str
    start: int
    args_start: int
    args_end: int
    opening: int
    closing: int
    args: list


def functions(text):
    clean = mask(text)
    result = {}
    for match in re.finditer(r'\bfunction\s+([\w:]+)\s*\(([^)]*)\)\s*\{', clean, re.I):
        opening = match.end()-1
        depth=1; end=opening+1
        while end < len(clean) and depth:
            depth += (clean[end]=='{') - (clean[end]=='}'); end+=1
        if depth: raise ValueError('Unclosed function: '+match[1])
        key=match[1].lower()
        if key in result: raise ValueError('Duplicate function: '+key)
        args=[x.strip() for x in text[match.start(2):match.end(2)].split(',') if x.strip()]
        result[key]=Function(match[1],match.start(),match.start(2),match.end(2),opening,end-1,args)
    return result
