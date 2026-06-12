#!/bin/bash
find . -name "*:Zone.Identifier" -type f -delete
find . | grep -E "(__pycache__|\.pyc|\.pyo$)" | xargs rm -rf
find . -name '.DS_Store' -type f -delete
find . -name '._*' -type f -delete
rm -rf ./{,_.}{fseventsd,Spotlight-V*,Trashes} 2>/dev/null
