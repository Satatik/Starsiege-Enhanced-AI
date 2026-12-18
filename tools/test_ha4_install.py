"""Offline mission-integration regression checks. Never launch Starsiege."""
import json
from pathlib import Path
import re
import tempfile
import unittest
from unittest.mock import patch

import prepare_ha4 as port


def functions(source):
    # Keep character positions while masking strings/comments for brace matching.
    text = source.decode('ascii')
    masked = re.sub(r'"(?:\\.|[^"\\])*"|//[^\r\n]*',
                    lambda match: ' ' * len(match[0]), text)
    result = {}
    for match in re.finditer(r'function\s+([\w:]+)\s*\([^)]*\)\s*\{', masked):
        depth = 1
        end = match.end()
        while depth and end < len(masked):
            depth += (masked[end] == '{') - (masked[end] == '}')
            end += 1
        if depth or match[1] in result:
            raise AssertionError('Unbalanced or duplicate function: ' + match[1])
        result[match[1]] = text[match.start():end]
    return result


