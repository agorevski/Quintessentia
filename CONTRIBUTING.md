# Contributing to Quintessentia

Thank you for your interest in contributing! This document provides guidelines for contributing to the Quintessentia project.

## Prerequisites

- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
- [FFmpeg](https://ffmpeg.org/download.html) (required for audio processing)
- Azure OpenAI access (for production mode; development uses mock services)

## Getting Started

1. Fork and clone the repository
2. Copy `src/Quintessentia/appsettings.template.json` to `src/Quintessentia/appsettings.json`
3. Configure your settings in `appsettings.json`
4. Run in development mode:
   ```bash
   cd src/Quintessentia
   dotnet run --environment Development
   ```

## Development

### Building

```bash
dotnet build
```

### Running Tests

```bash
dotnet test
```

### Development Mode

In Development mode, the application uses mock services (`MockAzureOpenAIService`, `LocalFileStorageService`, `LocalFileMetadataService`) that don't require Azure credentials.

## Code Standards

- Follow existing code conventions in the repository
- Use interface-based abstractions for services (see `Services/Contracts/`)
- Use structured logging with named parameters
- Include `CancellationToken` in all async methods
- Add XML documentation to public APIs
- Ensure `TreatWarningsAsErrors` is satisfied (zero warnings)

## Pull Request Process

1. Create a feature branch from `main`
2. Make your changes with clear, focused commits
3. Ensure all tests pass and the build is clean
4. The CI pipeline enforces code coverage thresholds
5. Submit a PR with a clear description of the changes

## Architecture Overview

- **Controllers**: Thin facade pattern — `AudioController` delegates to focused controllers
- **Services**: Interface-based with environment-based swapping (dev vs production)
- **Constants**: Centralized in `Constants/ProcessingConstants.cs`
- **Security**: SSRF protection via `UrlValidator`, correlation IDs via middleware

## Reporting Issues

Please use GitHub Issues to report bugs or request features. Include:
- Clear description of the problem or enhancement
- Steps to reproduce (for bugs)
- Expected vs actual behavior
