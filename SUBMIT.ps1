# EZCode Git Submit Script
# Version: v26.1-20260609

Write-Host "========================================" -ForegroundColor Cyan
Write-Host "  EZCode GitHub Submit" -ForegroundColor Cyan
Write-Host "  Version: v26.1-20260609" -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan
Write-Host ""

# Navigate to repo
Set-Location 'C:\Users\Sails\Documents\Workspace\NormalWorkspace\Coding\EZCode'

# Check git status
Write-Host "[1/4] Checking repository..." -ForegroundColor Yellow
$status = git status --short
if ($status) {
    Write-Host "  Changes detected:" -ForegroundColor Gray
    Write-Host $status -ForegroundColor White
} else {
    Write-Host "  No changes to commit" -ForegroundColor Yellow
}

# Add all files
Write-Host "[2/4] Adding files..." -ForegroundColor Yellow
git add .
Write-Host "  Files added" -ForegroundColor Green

# Commit
Write-Host "[3/4] Committing..." -ForegroundColor Yellow
git commit -m "v26.1-20260609: Phase 1 & 2 complete

- Real project scanner with file system traversal
- Real code analyzer (30+ languages, counts lines)
- Real directory tree generator
- Real Git operations using git CLI
- MCP server with 5 real tools (no fake data)
- EZCode.Host with self-contained EXE
- 6 extension packages
- MIT License

Version: v26.1-20260609
Format: v{yy}.{commits}-{date}" -ErrorAction SilentlyContinue

if ($LASTEXITCODE -eq 0) {
    Write-Host "  Committed successfully" -ForegroundColor Green
} else {
    Write-Host "  Nothing to commit or error occurred" -ForegroundColor Yellow
}

# Create tag
Write-Host "[4/4] Creating tag..." -ForegroundColor Yellow
git tag -a "v26.1-20260609" -m "Release v26.1-20260609

EZCode Agent IDE - Phase 1 & 2 Complete
- Real implementations (no fake data)
- Project scanning
- Code analysis
- Git operations
- MCP protocol support" -ErrorAction SilentlyContinue

if ($LASTEXITCODE -eq 0) {
    Write-Host "  Tag created: v26.1-20260609" -ForegroundColor Green
} else {
    Write-Host "  Tag may already exist" -ForegroundColor Yellow
}

Write-Host ""
Write-Host "========================================" -ForegroundColor Green
Write-Host "  Ready to push!" -ForegroundColor Green
Write-Host "========================================" -ForegroundColor Green
Write-Host ""
Write-Host "Next steps:" -ForegroundColor Cyan
Write-Host "  1. Push commits:" -ForegroundColor White
Write-Host "     git push origin main" -ForegroundColor Yellow
Write-Host "  2. Push tag:" -ForegroundColor White
Write-Host "     git push origin v26.1-20260609" -ForegroundColor Yellow
Write-Host "  3. Create Release on GitHub" -ForegroundColor White
Write-Host "     https://github.com/StarsailsClover/EZCode/releases" -ForegroundColor Yellow
Write-Host ""
