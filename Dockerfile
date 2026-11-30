# Stage 1: Use the .NET SDK and restore dependencies from project files.
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /source
COPY src/CourtBookingManagement.Api/CourtBookingManagement.Api.csproj src/CourtBookingManagement.Api/
COPY src/CourtBookingManagement.Application/CourtBookingManagement.Application.csproj src/CourtBookingManagement.Application/
COPY src/CourtBookingManagement.Domain/CourtBookingManagement.Domain.csproj src/CourtBookingManagement.Domain/
COPY src/CourtBookingManagement.Infrastructure/CourtBookingManagement.Infrastructure.csproj src/CourtBookingManagement.Infrastructure/
RUN dotnet restore src/CourtBookingManagement.Api/CourtBookingManagement.Api.csproj

# Copy the application projects and publish the Release build.
COPY src/ src/
RUN dotnet publish src/CourtBookingManagement.Api/CourtBookingManagement.Api.csproj \
    --configuration Release --no-restore --output /app/publish /p:UseAppHost=false

# Stage 2: Copy only the publish output into the ASP.NET runtime image.
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish/ ./

# Configure the default HTTP port and send application logs to Render.
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=10000 \
    Serilog__WriteTo__0__Name=Console
EXPOSE 10000

# Run the API as the image's built-in unprivileged user.
USER $APP_UID
ENTRYPOINT ["dotnet", "CourtBookingManagement.Api.dll"]
