import Foundation
import Observation

struct DailyWeather: Equatable {
    let day: String
    let code: Int
    let high: Double
    let low: Double
    var symbol: String { WeatherService.symbol(for: code) }
}

/// Daily forecast from Open-Meteo (free, no account or API key).
@MainActor @Observable final class WeatherService {
    private(set) var days: [String: DailyWeather] = [:]
    private(set) var locationName: String?
    private(set) var status: String?

    nonisolated static func key(for date: Date, calendar: Calendar = .current) -> String {
        let c = calendar.dateComponents([.year, .month, .day], from: date)
        return String(format: "%04d-%02d-%02d", c.year ?? 0, c.month ?? 0, c.day ?? 0)
    }

    func weather(for date: Date) -> DailyWeather? { days[Self.key(for: date)] }

    func refresh(city: String, fahrenheit: Bool) async {
        let trimmed = city.trimmingCharacters(in: .whitespaces)
        guard !trimmed.isEmpty else { days = [:]; locationName = nil; status = nil; return }
        do {
            var g = URLComponents(string: "https://geocoding-api.open-meteo.com/v1/search")!
            g.queryItems = [.init(name: "name", value: trimmed), .init(name: "count", value: "1")]
            let (geoData, _) = try await URLSession.shared.data(from: g.url!)
            let geo = try JSONDecoder().decode(GeoResponse.self, from: geoData)
            guard let place = geo.results?.first else { status = "Couldn’t find “\(trimmed)”."; days = [:]; return }

            var f = URLComponents(string: "https://api.open-meteo.com/v1/forecast")!
            f.queryItems = [
                .init(name: "latitude", value: String(place.latitude)),
                .init(name: "longitude", value: String(place.longitude)),
                .init(name: "daily", value: "weather_code,temperature_2m_max,temperature_2m_min"),
                .init(name: "timezone", value: "auto"),
                .init(name: "forecast_days", value: "16"),
                .init(name: "temperature_unit", value: fahrenheit ? "fahrenheit" : "celsius"),
            ]
            let (fcData, _) = try await URLSession.shared.data(from: f.url!)
            let fc = try JSONDecoder().decode(ForecastResponse.self, from: fcData)
            var map: [String: DailyWeather] = [:]
            for (i, day) in fc.daily.time.enumerated() {
                guard let hi = fc.daily.temperature_2m_max[safe: i] ?? nil,
                      let lo = fc.daily.temperature_2m_min[safe: i] ?? nil else { continue }
                map[day] = DailyWeather(day: day, code: (fc.daily.weather_code[safe: i] ?? nil) ?? 0, high: hi, low: lo)
            }
            days = map
            locationName = [place.name, place.admin1, place.country].compactMap { $0 }.joined(separator: ", ")
            status = nil
        } catch {
            status = "Weather unavailable: \(error.localizedDescription)"
        }
    }

    nonisolated static func symbol(for code: Int) -> String {
        switch code {
        case 0: "sun.max.fill"
        case 1, 2: "cloud.sun.fill"
        case 3: "cloud.fill"
        case 45, 48: "cloud.fog.fill"
        case 51...57: "cloud.drizzle.fill"
        case 61...67, 80...82: "cloud.rain.fill"
        case 71...77, 85, 86: "cloud.snow.fill"
        case 95...99: "cloud.bolt.rain.fill"
        default: "cloud.fill"
        }
    }

    private struct GeoResponse: Decodable {
        struct Place: Decodable {
            let name: String
            let latitude: Double
            let longitude: Double
            let admin1: String?
            let country: String?
        }
        let results: [Place]?
    }

    private struct ForecastResponse: Decodable {
        struct Daily: Decodable {
            let time: [String]
            let weather_code: [Int?]
            let temperature_2m_max: [Double?]
            let temperature_2m_min: [Double?]
        }
        let daily: Daily
    }
}

extension Array {
    subscript(safe i: Int) -> Element? { indices.contains(i) ? self[i] : nil }
}
